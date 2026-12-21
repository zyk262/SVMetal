// SVMetal v0.7.7 — macOS Guest Bidirectional Plain-Text Clipboard Agent
//
// Uses macOS native AppleUSBFTDI driver over QEMU's local usb-serial device
// (/dev/cu.usbserial-SVCLIP077 or /dev/cu.usbserial-*).
// No third-party kext, no SIP disable, no network, and NEVER logs clipboard plaintext.
//
// Build on macOS:
//   swiftc -O -framework AppKit -framework CryptoKit SVClipAgent.swift -o svclip-agent

import AppKit
import CryptoKit
import Darwin
import Foundation

private let kMaxTextBytes = 1024 * 1024 // 1 MiB safety cap
private let kProtocolVersion = 1
private let kPollInterval: TimeInterval = 0.15

struct ClipFrame: Codable {
    let v: Int
    let t: String
    let origin: String
    let seq: Int?
    let len: Int?
    let sha: String?
    let b64: String?
}

final class PrivacyLog {
    private let lock = NSLock()
    private let fileHandle: FileHandle?
    private let fmt = ISO8601DateFormatter()

    init(path: String?) {
        if let path = path {
            let url = URL(fileURLWithPath: path)
            try? FileManager.default.createDirectory(
                at: url.deletingLastPathComponent(),
                withIntermediateDirectories: true
            )
            if !FileManager.default.fileExists(atPath: path) {
                FileManager.default.createFile(atPath: path, contents: nil)
            }
            self.fileHandle = try? FileHandle(forWritingTo: url)
            self.fileHandle?.seekToEndOfFile()
        } else {
            self.fileHandle = nil
        }
    }

    func info(_ msg: String) {
        let line = "\(fmt.string(from: Date())) [svclip-mac] \(msg)\n"
        lock.lock()
        defer { lock.unlock() }
        if let fh = fileHandle, let data = line.data(using: .utf8) {
            fh.write(data)
        } else {
            fputs(line, stderr)
        }
    }
}

private func sha256Hex(_ data: Data) -> String {
    let digest = SHA256.hash(data: data)
    return digest.map { String(format: "%02x", $0) }.joined()
}

private func normalizeLF(_ text: String) -> String {
    return text.replacingOccurrences(of: "\r\n", with: "\n")
               .replacingOccurrences(of: "\r", with: "\n")
}

private func findSerialDevice(explicit: String?) -> String? {
    if let explicit = explicit, FileManager.default.fileExists(atPath: explicit) {
        return explicit
    }
    let dev = "/dev"
    guard let entries = try? FileManager.default.contentsOfDirectory(atPath: dev) else {
        return nil
    }
    if entries.contains("cu.usbserial-SVCLIP077") {
        return "/dev/cu.usbserial-SVCLIP077"
    }
    if let match = entries.sorted().first(where: { $0.hasPrefix("cu.usbserial") }) {
        return "/dev/\(match)"
    }
    return nil
}

private func openSerialPort(path: String) -> Int32 {
    let fd = open(path, O_RDWR | O_NOCTTY | O_NONBLOCK)
    if fd < 0 { return -1 }

    var tio = termios()
    if tcgetattr(fd, &tio) == 0 {
        cfmakeraw(&tio)
        cfsetispeed(&tio, speed_t(B115200))
        cfsetospeed(&tio, speed_t(B115200))
        tio.c_cflag |= tcflag_t(CLOCAL | CREAD)
        tio.c_cflag &= ~tcflag_t(CRTSCTS)
        _ = tcsetattr(fd, TCSANOW, &tio)
    }
    return fd
}

final class SVClipAgent {
    private let explicitDevice: String?
    private let log: PrivacyLog
    private let stateLock = NSLock()
    private let writeLock = NSLock()

    private var running = true
    private var fd: Int32 = -1
    private var txSeq = 0
    private var lastChangeCount: Int = NSPasteboard.general.changeCount
    private var lastSentSha: String? = nil
    private var lastRemoteSha: String? = nil

    init(explicitDevice: String?, log: PrivacyLog) {
        self.explicitDevice = explicitDevice
        self.log = log
        if let current = NSPasteboard.general.string(forType: .string) {
            let norm = normalizeLF(current)
            self.lastSentSha = sha256Hex(Data(norm.utf8))
        }
    }

    func stop() {
        stateLock.lock()
        running = false
        let currentFd = fd
        fd = -1
        stateLock.unlock()
        if currentFd >= 0 {
            close(currentFd)
        }
    }

    private func isRunning() -> Bool {
        stateLock.lock()
        defer { stateLock.unlock() }
        return running
    }

    private func writeAll(_ data: Data) -> Bool {
        writeLock.lock()
        defer { writeLock.unlock() }
        stateLock.lock()
        let currentFd = fd
        stateLock.unlock()
        if currentFd < 0 { return false }

        return data.withUnsafeBytes { rawBuf -> Bool in
            guard let base = rawBuf.baseAddress else { return false }
            var offset = 0
            var retries = 0
            while offset < data.count {
                let n = write(currentFd, base.advanced(by: offset), data.count - offset)
                if n > 0 {
                    offset += n
                    retries = 0
                } else if n < 0 && (errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR) {
                    retries += 1
                    if retries > 200 { return false }
                    usleep(5000)
                } else {
                    return false
                }
            }
            return true
        }
    }

    private func sendText(_ text: String) {
        let canonical = normalizeLF(text)
        let payload = Data(canonical.utf8)
        if payload.count > kMaxTextBytes {
            log.info("drop mac->win oversized bytes=\(payload.count)")
            return
        }
        let sha = sha256Hex(payload)
        stateLock.lock()
        if sha == lastSentSha || sha == lastRemoteSha {
            stateLock.unlock()
            return
        }
        txSeq += 1
        let seq = txSeq
        stateLock.unlock()

        let frame = ClipFrame(
            v: kProtocolVersion,
            t: "clip",
            origin: "mac",
            seq: seq,
            len: payload.count,
            sha: sha,
            b64: payload.base64EncodedString()
        )
        guard var encoded = try? JSONEncoder().encode(frame) else { return }
        encoded.append(0x0A)
        if writeAll(encoded) {
            stateLock.lock()
            lastSentSha = sha
            stateLock.unlock()
            log.info("sync mac->win bytes=\(payload.count) sha=\(sha.prefix(8))")
        }
    }

    private func handleLine(_ line: Data) {
        guard let frame = try? JSONDecoder().decode(ClipFrame.self, from: line),
              frame.v == kProtocolVersion else { return }
        if frame.t == "ping" {
            let pong = Data("{\"v\":1,\"t\":\"pong\",\"origin\":\"mac\"}\n".utf8)
            _ = writeAll(pong)
            return
        }
        guard frame.t == "clip", frame.origin == "win", let b64 = frame.b64,
              let raw = Data(base64Encoded: b64) else { return }
        if raw.count > kMaxTextBytes {
            log.info("drop win->mac oversized bytes=\(raw.count)")
            return
        }
        let sha = sha256Hex(raw)
        if let expected = frame.sha, expected != sha {
            log.info("drop win->mac sha mismatch")
            return
        }
        guard let text = String(data: raw, encoding: .utf8) else { return }
        let canonical = normalizeLF(text)
        let canonicalSha = sha256Hex(Data(canonical.utf8))

        stateLock.lock()
        if canonicalSha == lastRemoteSha || canonicalSha == lastSentSha {
            stateLock.unlock()
            log.info("skip dup win->mac bytes=\(raw.count) sha=\(canonicalSha.prefix(8))")
            return
        }
        stateLock.unlock()

        // Update NSPasteboard safely on main queue
        DispatchQueue.main.sync {
            let pb = NSPasteboard.general
            pb.clearContents()
            let ok = pb.setString(canonical, forType: .string)
            self.stateLock.lock()
            if ok {
                self.lastRemoteSha = canonicalSha
                self.lastSentSha = canonicalSha
                self.lastChangeCount = pb.changeCount
            }
            self.stateLock.unlock()
            if ok {
                self.log.info("sync win->mac bytes=\(raw.count) sha=\(canonicalSha.prefix(8))")
            } else {
                self.log.info("warn win->mac pasteboard write failed")
            }
        }
    }

    func start() {
        log.info("starting macOS clipboard agent")

        // Clipboard polling timer on main runloop
        let timer = Timer(timeInterval: kPollInterval, repeats: true) { [weak self] _ in
            guard let self = self, self.isRunning() else { return }
            let pb = NSPasteboard.general
            let cc = pb.changeCount
            self.stateLock.lock()
            let changed = (cc != self.lastChangeCount)
            if changed { self.lastChangeCount = cc }
            self.stateLock.unlock()
            if changed, let text = pb.string(forType: .string) {
                self.sendText(text)
            }
        }
        RunLoop.main.add(timer, forMode: .common)

        // Serial I/O loop on background thread
        let ioThread = Thread { [weak self] in
            guard let self = self else { return }
            var buffer = Data()
            var tmp = [UInt8](repeating: 0, count: 4096)

            while self.isRunning() {
                guard let devPath = findSerialDevice(explicit: self.explicitDevice) else {
                    Thread.sleep(forTimeInterval: 1.0)
                    continue
                }
                let opened = openSerialPort(path: devPath)
                if opened < 0 {
                    Thread.sleep(forTimeInterval: 1.0)
                    continue
                }
                self.stateLock.lock()
                self.fd = opened
                self.stateLock.unlock()
                self.log.info("opened serial device \(devPath)")
                buffer.removeAll(keepingCapacity: true)

                while self.isRunning() {
                    var pfd = pollfd(fd: opened, events: Int16(POLLIN), revents: 0)
                    let pr = poll(&pfd, 1, 250)
                    if pr < 0 {
                        if errno == EINTR { continue }
                        break
                    }
                    if pr == 0 { continue }
                    if (pfd.revents & Int16(POLLHUP | POLLERR | POLLNVAL)) != 0 {
                        break
                    }
                    let n = read(opened, &tmp, tmp.count)
                    if n > 0 {
                        buffer.append(contentsOf: tmp[0..<n])
                        if buffer.count > (kMaxTextBytes * 2) {
                            buffer.removeAll(keepingCapacity: true)
                            continue
                        }
                        while let nl = buffer.firstIndex(of: 0x0A) {
                            let line = buffer.subdata(in: 0..<nl)
                            buffer.removeSubrange(0...nl)
                            if !line.isEmpty {
                                self.handleLine(line)
                            }
                        }
                    } else if n == 0 {
                        break
                    } else if errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR {
                        break
                    }
                }

                self.stateLock.lock()
                if self.fd == opened { self.fd = -1 }
                self.stateLock.unlock()
                close(opened)
                self.log.info("closed serial device \(devPath), waiting to reconnect")
                Thread.sleep(forTimeInterval: 0.5)
            }
        }
        ioThread.start()
        RunLoop.main.run()
    }
}

// Parse CLI args: [--device /dev/cu.usbserial-...] [--log /path/to/log]
var explicitDevice: String? = nil
var logPath: String? = NSHomeDirectory() + "/Library/Logs/svclip-agent.log"
var i = 1
let argv = CommandLine.arguments
while i < argv.count {
    if argv[i] == "--device", i + 1 < argv.count {
        explicitDevice = argv[i + 1]
        i += 2
    } else if argv[i] == "--log", i + 1 < argv.count {
        logPath = argv[i + 1]
        i += 2
    } else if argv[i] == "--stderr" {
        logPath = nil
        i += 1
    } else {
        i += 1
    }
}

let logger = PrivacyLog(path: logPath)
let agent = SVClipAgent(explicitDevice: explicitDevice, log: logger)

let sigInt = DispatchSource.makeSignalSource(signal: SIGINT, queue: .main)
let sigTerm = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .main)
signal(SIGINT, SIG_IGN)
signal(SIGTERM, SIG_IGN)
sigInt.setEventHandler {
    logger.info("SIGINT received, exiting")
    agent.stop()
    exit(0)
}
sigTerm.setEventHandler {
    logger.info("SIGTERM received, exiting")
    agent.stop()
    exit(0)
}
sigInt.resume()
sigTerm.resume()

agent.start()
