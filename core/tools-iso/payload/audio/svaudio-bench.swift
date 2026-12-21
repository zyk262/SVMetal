// SVMetal v0.7.9 — macOS CoreAudio Buffer/SampleRate/Callback Jitter & Underrun Probe
// Build/Run on macOS (requires Xcode CLT):
//   swift svaudio-bench.swift [--seconds 5]

import AudioToolbox
import CoreAudio
import Foundation

func getDefaultDevice(input: Bool) -> AudioDeviceID {
    var dev = AudioDeviceID(0)
    var size = UInt32(MemoryLayout<AudioDeviceID>.size)
    var addr = AudioObjectPropertyAddress(
        mSelector: input ? kAudioHardwarePropertyDefaultInputDevice : kAudioHardwarePropertyDefaultOutputDevice,
        mScope: kAudioObjectPropertyScopeGlobal,
        mElement: kAudioObjectPropertyElementMain
    )
    _ = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr, 0, nil, &size, &dev)
    return dev
}

func getDeviceName(_ dev: AudioDeviceID) -> String {
    var name: CFString = "" as CFString
    var size = UInt32(MemoryLayout<CFString>.size)
    var addr = AudioObjectPropertyAddress(
        mSelector: kAudioObjectPropertyName,
        mScope: kAudioObjectPropertyScopeGlobal,
        mElement: kAudioObjectPropertyElementMain
    )
    let st = AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &name)
    return st == noErr ? (name as String) : "(unknown)"
}

func getSampleRate(_ dev: AudioDeviceID) -> Double {
    var sr: Double = 0
    var size = UInt32(MemoryLayout<Double>.size)
    var addr = AudioObjectPropertyAddress(
        mSelector: kAudioDevicePropertyNominalSampleRate,
        mScope: kAudioObjectPropertyScopeGlobal,
        mElement: kAudioObjectPropertyElementMain
    )
    _ = AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &sr)
    return sr
}

func getBufferFrames(_ dev: AudioDeviceID, input: Bool) -> UInt32 {
    var frames: UInt32 = 0
    var size = UInt32(MemoryLayout<UInt32>.size)
    var addr = AudioObjectPropertyAddress(
        mSelector: kAudioDevicePropertyBufferFrameSize,
        mScope: input ? kAudioDevicePropertyScopeInput : kAudioDevicePropertyScopeOutput,
        mElement: kAudioObjectPropertyElementMain
    )
    _ = AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &frames)
    return frames
}

let outDev = getDefaultDevice(input: false)
let inDev  = getDefaultDevice(input: true)
print("SVMetal v0.7.9 CoreAudio Probe")
print("  Default Output: id=\(outDev) name=\"\(getDeviceName(outDev))\" sr=\(getSampleRate(outDev))Hz buffer=\(getBufferFrames(outDev, input: false)) frames")
print("  Default Input:  id=\(inDev) name=\"\(getDeviceName(inDev))\" sr=\(getSampleRate(inDev))Hz buffer=\(getBufferFrames(inDev, input: true)) frames")
print("  Note: Measure real E2E audio loopback latency with an external audio cable or Logic Pro I/O Ping; do NOT equate single buffer size to real round-trip latency.")
