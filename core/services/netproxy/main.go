package main

import (
	"context"
	"encoding/binary"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"

	"gvisor.dev/gvisor/pkg/buffer"
	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/link/channel"
	"gvisor.dev/gvisor/pkg/tcpip/network/arp"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/icmp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
	"gvisor.dev/gvisor/pkg/waiter"
)

type proxyCandidate struct {
	Addr string
	Name string
}

type StatusSnapshot struct {
	Running         bool   `json:"running"`
	Pid             int    `json:"pid"`
	ListenAddr      string `json:"listen_addr"`
	State           string `json:"state"`
	Mode            string `json:"mode"`
	ActiveProxy     string `json:"active_proxy"`
	ActiveProxyName string `json:"active_proxy_name"`
	QemuConnected   bool   `json:"qemu_connected"`
	FailClosed      bool   `json:"fail_closed"`
	ActiveTCP       int64  `json:"active_tcp"`
	ActiveUDP       int64  `json:"active_udp"`
	TotalTCP        int64  `json:"total_tcp"`
	TotalUDP        int64  `json:"total_udp"`
	TotalDNS        int64  `json:"total_dns"`
	TotalLocal      int64  `json:"total_local"`
	BlockedTotal    int64  `json:"blocked_total"`
	TxBytes         int64  `json:"tx_bytes"`
	RxBytes         int64  `json:"rx_bytes"`
	UpdatedUTC      string `json:"updated_utc"`
}

type TransparentGateway struct {
	candidates []proxyCandidate
	statusFile string
	stopFile   string

	mu              sync.RWMutex
	activeProxy     string
	activeProxyName string
	listenAddr      string
	proxyUp         bool
	lastVerifiedAt  time.Time
	qemuConnected   bool
	guestMAC        [6]byte
	hasGuestMAC     bool

	stack   *stack.Stack
	linkEP  *channel.Endpoint
	txMu    sync.Mutex
	txConn  net.Conn
	ctx     context.Context
	cancel  context.CancelFunc
	stopCh  chan struct{}
	stopped atomic.Bool

	activeTCP    atomic.Int64
	activeUDP    atomic.Int64
	totalTCP     atomic.Int64
	totalUDP     atomic.Int64
	totalDNS     atomic.Int64
	totalLocal   atomic.Int64
	blockedTotal atomic.Int64
	txBytes      atomic.Int64
	rxBytes      atomic.Int64
}

func newGateway(candidates []proxyCandidate, statusFile, stopFile string) (*TransparentGateway, error) {
	ctx, cancel := context.WithCancel(context.Background())
	g := &TransparentGateway{
		candidates: candidates,
		statusFile: statusFile,
		stopFile:   stopFile,
		ctx:        ctx,
		cancel:     cancel,
		stopCh:     make(chan struct{}),
	}

	s := stack.New(stack.Options{
		NetworkProtocols:   []stack.NetworkProtocolFactory{ipv4.NewProtocol, arp.NewProtocol},
		TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol, udp.NewProtocol, icmp.NewProtocol4},
	})

	// Configure generous TCP buffers & SACK for long-lived high-throughput macOS streams (Codex/HTTP2/AppStore)
	sack := tcpip.TCPSACKEnabled(true)
	_ = s.SetTransportProtocolOption(tcp.ProtocolNumber, &sack)
	recBuf := tcpip.TCPReceiveBufferSizeRangeOption{Min: 4096, Default: 512 * 1024, Max: 4 * 1024 * 1024}
	_ = s.SetTransportProtocolOption(tcp.ProtocolNumber, &recBuf)
	sndBuf := tcpip.TCPSendBufferSizeRangeOption{Min: 4096, Default: 512 * 1024, Max: 4 * 1024 * 1024}
	_ = s.SetTransportProtocolOption(tcp.ProtocolNumber, &sndBuf)

	ep := channel.New(2048, 1500, "")
	const nicID tcpip.NICID = 1
	if err := s.CreateNIC(nicID, ep); err != nil {
		return nil, fmt.Errorf("CreateNIC: %v", err)
	}
	// Assign 10.0.2.2 and 10.0.2.3 locally so ICMP ping to gateway & DNS responds natively
	for _, ip := range [][4]byte{gwIP, dnsIP} {
		pa := tcpip.ProtocolAddress{
			Protocol: ipv4.ProtocolNumber,
			AddressWithPrefix: tcpip.AddressWithPrefix{
				Address:   tcpip.AddrFrom4(ip),
				PrefixLen: 24,
			},
		}
		if err := s.AddProtocolAddress(nicID, pa, stack.AddressProperties{}); err != nil {
			return nil, fmt.Errorf("AddProtocolAddress: %v", err)
		}
	}
	// Promiscuous + Spoofing lets gVisor accept and reply for ANY destination IP transparently!
	if err := s.SetPromiscuousMode(nicID, true); err != nil {
		return nil, fmt.Errorf("SetPromiscuousMode: %v", err)
	}
	if err := s.SetSpoofing(nicID, true); err != nil {
		return nil, fmt.Errorf("SetSpoofing: %v", err)
	}
	s.SetRouteTable([]tcpip.Route{
		{Destination: header.IPv4EmptySubnet, NIC: nicID},
	})

	// Register TCP Forwarder (max 2048 concurrent handshakes, 1 MiB receive window)
	tcpFwd := tcp.NewForwarder(s, 1024*1024, 2048, g.handleTCP)
	s.SetTransportProtocolHandler(tcp.ProtocolNumber, tcpFwd.HandlePacket)

	// Register UDP Forwarder
	udpFwd := udp.NewForwarder(s, g.handleUDP)
	s.SetTransportProtocolHandler(udp.ProtocolNumber, udpFwd.HandlePacket)

	g.stack = s
	g.linkEP = ep

	// Initial proxy health probe
	g.probeOnce()
	go g.txLoop()
	go g.healthLoop()
	return g, nil
}

func (g *TransparentGateway) probeOnce() {
	g.mu.RLock()
	oldAddr := g.activeProxy
	wasUp := g.proxyUp
	lastVer := g.lastVerifiedAt
	g.mu.RUnlock()

	// Probe candidates in priority order (v2rayN:10808 -> Clash Verge Rev:7897 -> Clash:7890).
	// On initial connect, failover, or every 25s, verify actual outbound DNS through SOCKS5 so
	// idle/zombie local helper ports (that pass 05 00 greeting then EOF) never mask proxy outages!
	for _, c := range g.candidates {
		if !probeSocks5(c.Addr, 1000*time.Millisecond) {
			continue
		}
		needOutboundCheck := (!wasUp || oldAddr != c.Addr || time.Since(lastVer) >= 25*time.Second)
		if needOutboundCheck && !probeSocks5Outbound(c.Addr, 2500*time.Millisecond) {
			continue
		}
		g.mu.Lock()
		g.proxyUp = true
		g.activeProxy = c.Addr
		g.activeProxyName = c.Name
		if needOutboundCheck {
			g.lastVerifiedAt = time.Now()
		}
		g.mu.Unlock()
		if !wasUp || oldAddr != c.Addr {
			log.Printf("[svnet-tproxy] host proxy CONNECTED -> %s (%s)", c.Name, c.Addr)
		}
		return
	}
	g.mu.Lock()
	g.proxyUp = false
	g.activeProxy = ""
	g.activeProxyName = ""
	g.lastVerifiedAt = time.Time{}
	g.mu.Unlock()
	if wasUp {
		log.Printf("[svnet-tproxy] host proxy DISCONNECTED -> FAIL-CLOSED active (external traffic blocked until proxy recovers)")
	}
}

func (g *TransparentGateway) getActiveProxy() (string, bool) {
	g.mu.RLock()
	defer g.mu.RUnlock()
	return g.activeProxy, g.proxyUp
}

func (g *TransparentGateway) Snapshot() StatusSnapshot {
	g.mu.RLock()
	up := g.proxyUp
	ap := g.activeProxy
	an := g.activeProxyName
	la := g.listenAddr
	qc := g.qemuConnected
	g.mu.RUnlock()

	st := "blocked_proxy_down"
	if up {
		st = "connected"
	}
	return StatusSnapshot{
		Running:         !g.stopped.Load(),
		Pid:             os.Getpid(),
		ListenAddr:      la,
		State:           st,
		Mode:            "global_transparent_proxy",
		ActiveProxy:     ap,
		ActiveProxyName: an,
		QemuConnected:   qc,
		FailClosed:      true,
		ActiveTCP:       g.activeTCP.Load(),
		ActiveUDP:       g.activeUDP.Load(),
		TotalTCP:        g.totalTCP.Load(),
		TotalUDP:        g.totalUDP.Load(),
		TotalDNS:        g.totalDNS.Load(),
		TotalLocal:      g.totalLocal.Load(),
		BlockedTotal:    g.blockedTotal.Load(),
		TxBytes:         g.txBytes.Load(),
		RxBytes:         g.rxBytes.Load(),
		UpdatedUTC:      time.Now().UTC().Format(time.RFC3339),
	}
}

func (g *TransparentGateway) writeStatusFile() {
	if g.statusFile == "" {
		return
	}
	b, err := json.MarshalIndent(g.Snapshot(), "", "  ")
	if err != nil {
		return
	}
	tmp := g.statusFile + ".tmp"
	if err := os.WriteFile(tmp, b, 0644); err == nil {
		_ = os.Rename(tmp, g.statusFile)
	}
}

func (g *TransparentGateway) healthLoop() {
	g.writeStatusFile()
	probeTk := time.NewTicker(2500 * time.Millisecond)
	statusTk := time.NewTicker(1500 * time.Millisecond)
	defer probeTk.Stop()
	defer statusTk.Stop()
	for {
		select {
		case <-g.stopCh:
			return
		case <-probeTk.C:
			g.probeOnce()
			g.writeStatusFile()
		case <-statusTk.C:
			if g.stopFile != "" {
				if _, err := os.Stat(g.stopFile); err == nil {
					log.Printf("[svnet-tproxy] stop file detected, shutting down cleanly")
					g.Close()
					return
				}
			}
			g.writeStatusFile()
		}
	}
}

func (g *TransparentGateway) sendEtherFrame(frame []byte) error {
	g.txMu.Lock()
	c := g.txConn
	if c == nil {
		g.txMu.Unlock()
		return io.ErrClosedPipe
	}
	var hdr [4]byte
	binary.BigEndian.PutUint32(hdr[:], uint32(len(frame)))
	_, err := c.Write(hdr[:])
	if err == nil {
		_, err = c.Write(frame)
	}
	g.txMu.Unlock()
	return err
}

// txLoop reads outgoing IPv4 packets produced by gVisor, wraps them in Ethernet headers, and sends them to QEMU.
func (g *TransparentGateway) txLoop() {
	for {
		pkt := g.linkEP.ReadContext(g.ctx)
		if pkt == nil {
			return
		}
		view := pkt.ToView()
		ipPayload := view.AsSlice()
		if len(ipPayload) > 0 {
			g.mu.RLock()
			dstMAC := g.guestMAC
			hasMAC := g.hasGuestMAC
			g.mu.RUnlock()
			if !hasMAC {
				dstMAC = [6]byte{0xff, 0xff, 0xff, 0xff, 0xff, 0xff}
			}
			frame := make([]byte, 14+len(ipPayload))
			copy(frame[0:6], dstMAC[:])
			copy(frame[6:12], gwMAC[:])
			binary.BigEndian.PutUint16(frame[12:14], etherTypeIPv4)
			copy(frame[14:], ipPayload)
			_ = g.sendEtherFrame(frame)
		}
		view.Release()
		pkt.DecRef()
	}
}

// ServeQEMUConn handles one QEMU -netdev socket TCP connection (4-byte BE length + raw Ethernet frame).
func (g *TransparentGateway) ServeQEMUConn(conn net.Conn) {
	if tc, ok := conn.(*net.TCPConn); ok {
		_ = tc.SetNoDelay(true)
	}
	g.txMu.Lock()
	if g.txConn != nil {
		_ = g.txConn.Close()
	}
	g.txConn = conn
	g.txMu.Unlock()

	g.mu.Lock()
	g.qemuConnected = true
	g.mu.Unlock()
	g.writeStatusFile()
	log.Printf("[svnet-tproxy] QEMU virtio-net connected from %s", conn.RemoteAddr())

	defer func() {
		g.txMu.Lock()
		if g.txConn == conn {
			g.txConn = nil
		}
		g.txMu.Unlock()
		_ = conn.Close()
		g.mu.Lock()
		g.qemuConnected = false
		g.mu.Unlock()
		g.writeStatusFile()
		log.Printf("[svnet-tproxy] QEMU virtio-net disconnected")
	}()

	var lenBuf [4]byte
	frameBuf := make([]byte, 65536)
	for {
		if _, err := io.ReadFull(conn, lenBuf[:]); err != nil {
			return
		}
		n := binary.BigEndian.Uint32(lenBuf[:])
		if n == 0 || n > 65536 {
			return
		}
		frame := frameBuf[:n]
		if _, err := io.ReadFull(conn, frame); err != nil {
			return
		}
		if len(frame) < 14 {
			continue
		}
		// Learn guest MAC from source Ethernet header
		if frame[6]&1 == 0 {
			g.mu.Lock()
			if !g.hasGuestMAC || g.guestMAC != [6]byte(frame[6:12]) {
				copy(g.guestMAC[:], frame[6:12])
				g.hasGuestMAC = true
			}
			g.mu.Unlock()
		}

		ethType := binary.BigEndian.Uint16(frame[12:14])
		switch ethType {
		case etherTypeARP:
			if reply := handleARP(frame); reply != nil {
				_ = g.sendEtherFrame(reply)
			}
		case etherTypeIPv4:
			if dhcpReply, handled := maybeHandleDHCP(frame); handled {
				if dhcpReply != nil {
					_ = g.sendEtherFrame(dhcpReply)
				}
				continue
			}
			// Inject raw IPv4 packet into gVisor netstack
			ipCopy := append([]byte(nil), frame[14:]...)
			pkt := stack.NewPacketBuffer(stack.PacketBufferOptions{
				Payload: buffer.MakeWithData(ipCopy),
			})
			g.linkEP.InjectInbound(ipv4.ProtocolNumber, pkt)
			pkt.DecRef()
		default:
			// Drop IPv6 (0x86DD) and non-IPv4 frames cleanly (matches ipv6=off, zero leak)
		}
	}
}

func (g *TransparentGateway) handleTCP(r *tcp.ForwarderRequest) {
	id := r.ID()
	dstIP := net.IP(id.LocalAddress.AsSlice()).To4()
	dstPort := id.LocalPort
	if dstIP == nil {
		r.Complete(true)
		return
	}

	var dst4 [4]byte
	copy(dst4[:], dstIP)

	// Rule 1: VM -> Host local services (10.0.2.2:<port>) -> direct 127.0.0.1:<port> (never proxied, never blocked)
	if dst4 == gwIP {
		g.totalLocal.Add(1)
		go g.bridgeTCP(r, fmt.Sprintf("127.0.0.1:%d", dstPort), nil, 0, true)
		return
	}

	// Rule 2: DNS over TCP (10.0.2.3:53 or any external *:53) -> strictly through host proxy!
	if dstPort == 53 || dst4 == dnsIP {
		targetDNS := dstIP
		if dst4 == dnsIP {
			targetDNS = net.IPv4(1, 1, 1, 1)
		}
		g.totalDNS.Add(1)
		go g.bridgeTCP(r, "", targetDNS, 53, false)
		return
	}

	// Block private/special non-routable destinations
	if isPrivateOrSpecialIP(dstIP) {
		r.Complete(true)
		return
	}

	// Rule 3: ALL external TCP -> strictly through host SOCKS5 proxy (fail-closed!)
	g.totalTCP.Add(1)
	go g.bridgeTCP(r, "", dstIP, dstPort, false)
}

func (g *TransparentGateway) bridgeTCP(r *tcp.ForwarderRequest, localAddr string, extIP net.IP, extPort uint16, isLocal bool) {
	var upstream net.Conn
	var err error
	if isLocal {
		upstream, err = net.DialTimeout("tcp", localAddr, 5*time.Second)
	} else {
		proxyAddr, up := g.getActiveProxy()
		if !up || proxyAddr == "" {
			g.blockedTotal.Add(1)
			r.Complete(true)
			return
		}
		upstream, err = dialSocks5TCP(proxyAddr, extIP, extPort, 10*time.Second)
		if err != nil {
			// Re-probe if connect failed so status reflects proxy outage fast
			g.blockedTotal.Add(1)
			go g.probeOnce()
			r.Complete(true)
			return
		}
	}
	if err != nil {
		r.Complete(true)
		return
	}

	var wq waiter.Queue
	ep, tcpErr := r.CreateEndpoint(&wq)
	if tcpErr != nil {
		upstream.Close()
		r.Complete(true)
		return
	}
	r.Complete(false)

	// Enable TCP keepalive on guest side too so long-lived streams stay healthy
	ep.SocketOptions().SetKeepAlive(true)
	kaIdle := tcpip.KeepaliveIdleOption(30 * time.Second)
	kaInt := tcpip.KeepaliveIntervalOption(15 * time.Second)
	_ = ep.SetSockOpt(&kaIdle)
	_ = ep.SetSockOpt(&kaInt)

	guestConn := gonet.NewTCPConn(&wq, ep)
	g.activeTCP.Add(1)
	defer func() {
		g.activeTCP.Add(-1)
		_ = guestConn.Close()
		_ = upstream.Close()
	}()

	var wg sync.WaitGroup
	wg.Add(2)

	// Guest -> Upstream
	go func() {
		defer wg.Done()
		buf := make([]byte, 128*1024)
		n, _ := io.CopyBuffer(upstream, guestConn, buf)
		g.txBytes.Add(n)
		if tc, ok := upstream.(*net.TCPConn); ok {
			_ = tc.CloseWrite()
		}
	}()

	// Upstream -> Guest
	go func() {
		defer wg.Done()
		buf := make([]byte, 128*1024)
		n, _ := io.CopyBuffer(guestConn, upstream, buf)
		g.rxBytes.Add(n)
		_ = guestConn.CloseWrite()
	}()

	wg.Wait()
}

func (g *TransparentGateway) handleUDP(r *udp.ForwarderRequest) {
	id := r.ID()
	dstIP := net.IP(id.LocalAddress.AsSlice()).To4()
	dstPort := id.LocalPort
	if dstIP == nil {
		return
	}
	var dst4 [4]byte
	copy(dst4[:], dstIP)

	// Ignore multicast/broadcast UDP (mDNS 224.0.0.251, SSDP, NetBIOS) cleanly
	if isPrivateOrSpecialIP(dstIP) {
		return
	}

	var wq waiter.Queue
	ep, err := r.CreateEndpoint(&wq)
	if err != nil {
		return
	}
	guestConn := gonet.NewUDPConn(&wq, ep)

	// Rule 1: Local Host UDP (10.0.2.2:<port>, e.g. SVMIDI 5004)
	if dst4 == gwIP {
		g.totalLocal.Add(1)
		go g.bridgeLocalUDP(guestConn, dstPort)
		return
	}

	// Rule 2: ALL DNS UDP (10.0.2.3:53 OR any external *:53 like 8.8.8.8:53 / 1.1.1.1:53!)
	if dstPort == 53 || dst4 == dnsIP {
		targetDNS := dstIP
		if dst4 == dnsIP {
			targetDNS = net.IPv4(1, 1, 1, 1)
		}
		g.totalDNS.Add(1)
		go g.handleGuestDNSUDP(guestConn, targetDNS)
		return
	}

	// Rule 3: ALL external UDP (including QUIC UDP/443!) -> strictly through SOCKS5 UDP ASSOCIATE (fail-closed!)
	g.totalUDP.Add(1)
	go g.bridgeProxyUDP(guestConn, dstIP, dstPort)
}

func (g *TransparentGateway) handleGuestDNSUDP(guestConn *gonet.UDPConn, targetDNS net.IP) {
	defer guestConn.Close()
	buf := make([]byte, 4096)
	for {
		_ = guestConn.SetReadDeadline(time.Now().Add(15 * time.Second))
		n, err := guestConn.Read(buf)
		if err != nil || n <= 0 {
			return
		}
		query := append([]byte(nil), buf[:n]...)
		proxyAddr, up := g.getActiveProxy()
		if !up || proxyAddr == "" {
			g.blockedTotal.Add(1)
			if sf := buildDNSServFail(query); sf != nil {
				_, _ = guestConn.Write(sf)
			}
			continue
		}
		// Resolve strictly through host proxy via SOCKS5 TCP DNS (reliable on both v2rayN & Clash Verge Rev)
		ans, qerr := queryDNSOverSocks5TCP(proxyAddr, targetDNS, query, 5*time.Second)
		if qerr != nil && !targetDNS.Equal(net.IPv4(8, 8, 8, 8)) {
			// Try fallback upstream 8.8.8.8:53 STILL strictly via the same host SOCKS5 proxy
			ans, qerr = queryDNSOverSocks5TCP(proxyAddr, net.IPv4(8, 8, 8, 8), query, 5*time.Second)
		}
		if qerr != nil {
			g.blockedTotal.Add(1)
			go g.probeOnce()
			if sf := buildDNSServFail(query); sf != nil {
				_, _ = guestConn.Write(sf)
			}
			continue
		}
		g.txBytes.Add(int64(len(query)))
		g.rxBytes.Add(int64(len(ans)))
		_, _ = guestConn.Write(ans)
	}
}

func (g *TransparentGateway) bridgeLocalUDP(guestConn *gonet.UDPConn, dstPort uint16) {
	defer guestConn.Close()
	uConn, err := net.DialUDP("udp4", nil, &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: int(dstPort)})
	if err != nil {
		return
	}
	defer uConn.Close()
	g.activeUDP.Add(1)
	defer g.activeUDP.Add(-1)

	done := make(chan struct{})
	go func() {
		defer close(done)
		buf := make([]byte, 65535)
		for {
			_ = uConn.SetReadDeadline(time.Now().Add(60 * time.Second))
			n, err := uConn.Read(buf)
			if err != nil {
				return
			}
			g.rxBytes.Add(int64(n))
			if _, err := guestConn.Write(buf[:n]); err != nil {
				return
			}
		}
	}()

	buf := make([]byte, 65535)
	for {
		_ = guestConn.SetReadDeadline(time.Now().Add(60 * time.Second))
		n, err := guestConn.Read(buf)
		if err != nil {
			break
		}
		g.txBytes.Add(int64(n))
		if _, err := uConn.Write(buf[:n]); err != nil {
			break
		}
	}
	_ = uConn.Close()
	<-done
}

func (g *TransparentGateway) bridgeProxyUDP(guestConn *gonet.UDPConn, dstIP net.IP, dstPort uint16) {
	defer guestConn.Close()
	proxyAddr, up := g.getActiveProxy()
	if !up || proxyAddr == "" {
		g.blockedTotal.Add(1)
		return
	}
	sess, err := dialSocks5UDP(proxyAddr, 5*time.Second)
	if err != nil {
		g.blockedTotal.Add(1)
		go g.probeOnce()
		return
	}
	defer sess.Close()
	g.activeUDP.Add(1)
	defer g.activeUDP.Add(-1)

	// Watch SOCKS5 TCP control channel: per RFC 1928, when control closes, terminate UDP relay!
	go func() {
		var tmp [16]byte
		for {
			if _, err := sess.ctrlConn.Read(tmp[:]); err != nil {
				sess.Close()
				guestConn.Close()
				return
			}
		}
	}()

	done := make(chan struct{})
	go func() {
		defer close(done)
		buf := make([]byte, 65535)
		for {
			_, _, payload, err := sess.RecvFrom(buf, 120*time.Second)
			if err != nil {
				return
			}
			g.rxBytes.Add(int64(len(payload)))
			if _, err := guestConn.Write(payload); err != nil {
				return
			}
		}
	}()

	buf := make([]byte, 65535)
	for {
		_ = guestConn.SetReadDeadline(time.Now().Add(120 * time.Second))
		n, err := guestConn.Read(buf)
		if err != nil {
			break
		}
		if _, stillUp := g.getActiveProxy(); !stillUp {
			g.blockedTotal.Add(1)
			break
		}
		g.txBytes.Add(int64(n))
		if err := sess.SendTo(dstIP, dstPort, buf[:n]); err != nil {
			g.blockedTotal.Add(1)
			break
		}
	}
	sess.Close()
	<-done
}

func (g *TransparentGateway) Close() {
	if g.stopped.Swap(true) {
		return
	}
	close(g.stopCh)
	if g.cancel != nil {
		g.cancel()
	}
	g.txMu.Lock()
	if g.txConn != nil {
		_ = g.txConn.Close()
		g.txConn = nil
	}
	g.txMu.Unlock()
	if g.linkEP != nil {
		g.linkEP.Close()
	}
	if g.stack != nil {
		g.stack.Close()
	}
	g.writeStatusFile()
}

func parseCandidates(spec string) []proxyCandidate {
	if strings.TrimSpace(spec) == "" {
		return []proxyCandidate{
			{Addr: "127.0.0.1:10808", Name: "v2rayN"},
			{Addr: "127.0.0.1:7897", Name: "Clash Verge Rev"},
			{Addr: "127.0.0.1:7890", Name: "Clash"},
		}
	}
	var out []proxyCandidate
	for _, part := range strings.Split(spec, ",") {
		part = strings.TrimSpace(part)
		if part == "" {
			continue
		}
		name := "Host Proxy"
		addr := part
		if strings.Contains(part, "=") {
			kv := strings.SplitN(part, "=", 2)
			name = strings.TrimSpace(kv[0])
			addr = strings.TrimSpace(kv[1])
		} else if strings.HasSuffix(part, ":10808") {
			name = "v2rayN"
		} else if strings.HasSuffix(part, ":7897") {
			name = "Clash Verge Rev"
		} else if strings.HasSuffix(part, ":7890") {
			name = "Clash"
		}
		out = append(out, proxyCandidate{Addr: addr, Name: name})
	}
	return out
}

func main() {
	listenAddr := flag.String("listen", "127.0.0.1:18120", "TCP address for QEMU -netdev socket,connect=...")
	statusAddr := flag.String("status-http", "", "Optional loopback HTTP address for /status JSON (e.g. 127.0.0.1:18121)")
	proxiesSpec := flag.String("proxies", "", "Comma-separated candidate SOCKS5 proxies (default: v2rayN:10808, Clash Verge:7897, Clash:7890)")
	statusFile := flag.String("status-file", "", "Optional JSON file path updated with live gateway status")
	stopFile := flag.String("stop-file", "", "Optional stop sentinel file path")
	parentPid := flag.Int("parent-pid", 0, "Optional parent PID; exit cleanly if parent exits")
	flag.Parse()

	candidates := parseCandidates(*proxiesSpec)
	gw, err := newGateway(candidates, *statusFile, *stopFile)
	if err != nil {
		log.Fatalf("[svnet-tproxy] init failed: %v", err)
	}
	defer gw.Close()

	ln, err := net.Listen("tcp4", *listenAddr)
	if err != nil {
		log.Fatalf("[svnet-tproxy] listen %s failed: %v", *listenAddr, err)
	}
	defer ln.Close()
	gw.mu.Lock()
	gw.listenAddr = ln.Addr().String()
	gw.mu.Unlock()
	gw.writeStatusFile()
	log.Printf("[svnet-tproxy] listening for QEMU -netdev socket on %s (fail-closed=true, candidates=%d)", ln.Addr().String(), len(candidates))

	if *parentPid > 0 {
		go func(ppid uint32) {
			const SYNCHRONIZE = 0x00100000
			h, err := syscall.OpenProcess(SYNCHRONIZE, false, ppid)
			if err != nil {
				gw.Close()
				return
			}
			defer syscall.CloseHandle(h)
			_, _ = syscall.WaitForSingleObject(h, syscall.INFINITE)
			log.Printf("[svnet-tproxy] parent PID %d exited; shutting down cleanly", ppid)
			gw.Close()
		}(uint32(*parentPid))
	}

	if *statusAddr != "" {
		mux := http.NewServeMux()
		mux.HandleFunc("/status", func(w http.ResponseWriter, r *http.Request) {
			w.Header().Set("Content-Type", "application/json")
			_ = json.NewEncoder(w).Encode(gw.Snapshot())
		})
		srv := &http.Server{Addr: *statusAddr, Handler: mux}
		go func() {
			if err := srv.ListenAndServe(); err != nil && err != http.ErrServerClosed {
				log.Printf("[svnet-tproxy] status http error: %v", err)
			}
		}()
	}

	// Clean exit on signal or stopCh
	sigCh := make(chan os.Signal, 2)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)
	go func() {
		select {
		case <-sigCh:
			gw.Close()
		case <-gw.stopCh:
		}
		_ = ln.Close()
	}()

	for {
		conn, err := ln.Accept()
		if err != nil {
			if gw.stopped.Load() {
				break
			}
			continue
		}
		go gw.ServeQEMUConn(conn)
	}
	log.Printf("[svnet-tproxy] stopped cleanly")
}
