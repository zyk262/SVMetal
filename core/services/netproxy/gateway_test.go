package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"io"
	"net"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"gvisor.dev/gvisor/pkg/buffer"
	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/link/channel"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
)

// mockSocks5 implements a real RFC 1928 SOCKS5 TCP CONNECT + UDP ASSOCIATE server for deterministic E2E testing.
type mockSocks5 struct {
	ln          net.Listener
	addr        string
	tcpCount    atomic.Int64
	udpCount    atomic.Int64
	dnsTcpCount atomic.Int64
	closed      atomic.Bool
	mu          sync.Mutex
	conns       []net.Conn
}

func startMockSocks5(t *testing.T, addr string) *mockSocks5 {
	t.Helper()
	ln, err := net.Listen("tcp4", addr)
	if err != nil {
		t.Fatalf("mockSocks5 listen: %v", err)
	}
	m := &mockSocks5{ln: ln, addr: ln.Addr().String()}
	go m.serve()
	return m
}

func (m *mockSocks5) Close() {
	m.closed.Store(true)
	_ = m.ln.Close()
	m.mu.Lock()
	for _, c := range m.conns {
		_ = c.Close()
	}
	m.conns = nil
	m.mu.Unlock()
}

func (m *mockSocks5) serve() {
	for {
		c, err := m.ln.Accept()
		if err != nil {
			return
		}
		m.mu.Lock()
		m.conns = append(m.conns, c)
		m.mu.Unlock()
		go m.handle(c)
	}
}

func (m *mockSocks5) handle(c net.Conn) {
	defer c.Close()
	var g [2]byte
	if _, err := io.ReadFull(c, g[:]); err != nil || g[0] != 5 {
		return
	}
	methods := make([]byte, g[1])
	if _, err := io.ReadFull(c, methods); err != nil {
		return
	}
	_, _ = c.Write([]byte{5, 0})

	var req [4]byte
	if _, err := io.ReadFull(c, req[:]); err != nil {
		return
	}
	if req[3] != 1 {
		return
	}
	var dst [6]byte
	if _, err := io.ReadFull(c, dst[:]); err != nil {
		return
	}
	dstIP := net.IPv4(dst[0], dst[1], dst[2], dst[3])
	dstPort := binary.BigEndian.Uint16(dst[4:6])

	switch req[1] {
	case 1: // CONNECT
		_, _ = c.Write([]byte{5, 0, 0, 1, 127, 0, 0, 1, 0, 0})
		if dstPort == 53 {
			m.dnsTcpCount.Add(1)
			var lb [2]byte
			if _, err := io.ReadFull(c, lb[:]); err != nil {
				return
			}
			qlen := int(binary.BigEndian.Uint16(lb[:]))
			q := make([]byte, qlen)
			if _, err := io.ReadFull(c, q); err != nil {
				return
			}
			// Synthetic valid DNS answer echoing txid + dstIP marker
			ans := append([]byte(nil), q...)
			ans[2] = 0x81
			ans[3] = 0x80
			ans = append(ans, []byte("PROXYDNS-"+dstIP.String())...)
			out := make([]byte, 2+len(ans))
			binary.BigEndian.PutUint16(out[0:2], uint16(len(ans)))
			copy(out[2:], ans)
			_, _ = c.Write(out)
			return
		}
		m.tcpCount.Add(1)
		// Echo back prefixed with SOCKS5-TCP:<dstIP>:<dstPort>:
		prefix := []byte("SOCKS5-TCP:" + dstIP.String() + ":")
		buf := make([]byte, 4096)
		for {
			n, err := c.Read(buf)
			if n > 0 {
				_, _ = c.Write(append(prefix, buf[:n]...))
			}
			if err != nil {
				return
			}
		}
	case 3: // UDP ASSOCIATE
		uConn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
		if err != nil {
			return
		}
		defer uConn.Close()
		uPort := uint16(uConn.LocalAddr().(*net.UDPAddr).Port)
		rep := []byte{5, 0, 0, 1, 127, 0, 0, 1, byte(uPort >> 8), byte(uPort)}
		_, _ = c.Write(rep)

		go func() {
			buf := make([]byte, 65535)
			for {
				n, raddr, err := uConn.ReadFromUDP(buf)
				if err != nil {
					return
				}
				if n < 10 {
					continue
				}
				m.udpCount.Add(1)
				reply := append([]byte(nil), buf[:10]...)
				reply = append(reply, []byte("SOCKS5-UDP:")...)
				reply = append(reply, buf[10:n]...)
				_, _ = uConn.WriteToUDP(reply, raddr)
			}
		}()
		var tmp [16]byte
		for {
			if _, err := c.Read(tmp[:]); err != nil {
				return
			}
		}
	}
}

// buildGuestStack creates a simulated macOS guest TCP/IP stack (10.0.2.15/24 -> gw 10.0.2.2) wired over a QEMU-framed TCP socket!
func connectSimulatedGuest(t *testing.T, gwAddr string) (*stack.Stack, net.Conn, chan []byte) {
	t.Helper()
	conn, err := net.DialTimeout("tcp4", gwAddr, 3*time.Second)
	if err != nil {
		t.Fatalf("guest dial gw: %v", err)
	}
	guestMAC := [6]byte{0x52, 0x54, 0x00, 0xaa, 0xbb, 0xcc}
	s := stack.New(stack.Options{
		NetworkProtocols:   []stack.NetworkProtocolFactory{ipv4.NewProtocol},
		TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol, udp.NewProtocol},
	})
	ep := channel.New(512, 1500, "")
	if err := s.CreateNIC(1, ep); err != nil {
		t.Fatalf("guest CreateNIC: %v", err)
	}
	_ = s.AddProtocolAddress(1, tcpip.ProtocolAddress{
		Protocol: ipv4.ProtocolNumber,
		AddressWithPrefix: tcpip.AddressWithPrefix{
			Address:   tcpip.AddrFrom4(guestIP),
			PrefixLen: 24,
		},
	}, stack.AddressProperties{})
	s.SetRouteTable([]tcpip.Route{{Destination: header.IPv4EmptySubnet, NIC: 1}})

	rawRxCh := make(chan []byte, 64)
	var txMu sync.Mutex
	sendFrame := func(frame []byte) {
		txMu.Lock()
		defer txMu.Unlock()
		var h [4]byte
		binary.BigEndian.PutUint32(h[:], uint32(len(frame)))
		_, _ = conn.Write(h[:])
		_, _ = conn.Write(frame)
	}

	// Guest stack -> QEMU wire
	go func() {
		for {
			pkt := ep.ReadContext(context.Background())
			if pkt == nil {
				return
			}
			v := pkt.ToView()
			ip := v.AsSlice()
			frame := make([]byte, 14+len(ip))
			copy(frame[0:6], gwMAC[:])
			copy(frame[6:12], guestMAC[:])
			binary.BigEndian.PutUint16(frame[12:14], etherTypeIPv4)
			copy(frame[14:], ip)
			sendFrame(frame)
			v.Release()
			pkt.DecRef()
		}
	}()

	// QEMU wire -> Guest stack (plus raw non-IPv4/DHCP capture)
	go func() {
		var lb [4]byte
		buf := make([]byte, 65536)
		for {
			if _, err := io.ReadFull(conn, lb[:]); err != nil {
				return
			}
			n := binary.BigEndian.Uint32(lb[:])
			if n == 0 || n > 65536 {
				return
			}
			if _, err := io.ReadFull(conn, buf[:n]); err != nil {
				return
			}
			frame := append([]byte(nil), buf[:n]...)
			ethType := binary.BigEndian.Uint16(frame[12:14])
			if ethType == etherTypeARP || (ethType == etherTypeIPv4 && len(frame) >= 42 && frame[23] == 17 && binary.BigEndian.Uint16(frame[34:36]) == 67) {
				select {
				case rawRxCh <- frame:
				default:
				}
				continue
			}
			if ethType == etherTypeIPv4 && len(frame) > 14 {
				pkt := stack.NewPacketBuffer(stack.PacketBufferOptions{
					Payload: buffer.MakeWithData(frame[14:]),
				})
				ep.InjectInbound(ipv4.ProtocolNumber, pkt)
				pkt.DecRef()
			}
		}
	}()
	return s, conn, rawRxCh
}

func TestTransparentProxyEndToEnd(t *testing.T) {
	// 1. Start Mock Host SOCKS5 Proxy (simulating v2rayN / Clash Verge Rev)
	mockProxy := startMockSocks5(t, "127.0.0.1:0")
	proxyAddr := mockProxy.addr

	// 2. Start Mock Local Windows Host Services (simulating SVTransfer/GuestHub TCP & SVMIDI UDP)
	localTCPLn, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer localTCPLn.Close()
	localTCPPort := uint16(localTCPLn.Addr().(*net.TCPAddr).Port)
	go func() {
		for {
			c, err := localTCPLn.Accept()
			if err != nil {
				return
			}
			go func(cc net.Conn) {
				defer cc.Close()
				b := make([]byte, 256)
				n, _ := cc.Read(b)
				_, _ = cc.Write(append([]byte("HOST-LOCAL-TCP:"), b[:n]...))
			}(c)
		}
	}()

	localUDPLn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer localUDPLn.Close()
	localUDPPort := uint16(localUDPLn.LocalAddr().(*net.UDPAddr).Port)
	go func() {
		b := make([]byte, 1024)
		for {
			n, ra, err := localUDPLn.ReadFromUDP(b)
			if err != nil {
				return
			}
			_, _ = localUDPLn.WriteToUDP(append([]byte("HOST-LOCAL-UDP:"), b[:n]...), ra)
		}
	}()

	// 3. Start TransparentGateway listening on ephemeral loopback port
	gw, err := newGateway([]proxyCandidate{{Addr: proxyAddr, Name: "MockProxy"}}, "", "")
	if err != nil {
		t.Fatal(err)
	}
	defer gw.Close()
	gwLn, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer gwLn.Close()
	go func() {
		for {
			c, err := gwLn.Accept()
			if err != nil {
				return
			}
			go gw.ServeQEMUConn(c)
		}
	}()

	// 4. Connect simulated macOS Guest over QEMU socket framing
	guestStack, guestWire, rawRx := connectSimulatedGuest(t, gwLn.Addr().String())
	defer guestWire.Close()
	defer guestStack.Close()
	time.Sleep(100 * time.Millisecond)

	// TEST A: ARP for 10.0.2.2 -> returns gwMAC
	arpReq := make([]byte, 42)
	copy(arpReq[0:6], []byte{0xff, 0xff, 0xff, 0xff, 0xff, 0xff})
	copy(arpReq[6:12], []byte{0x52, 0x54, 0x00, 0xaa, 0xbb, 0xcc})
	binary.BigEndian.PutUint16(arpReq[12:14], etherTypeARP)
	binary.BigEndian.PutUint16(arpReq[14:16], 1)
	binary.BigEndian.PutUint16(arpReq[16:18], etherTypeIPv4)
	arpReq[18], arpReq[19] = 6, 4
	binary.BigEndian.PutUint16(arpReq[20:22], 1)
	copy(arpReq[22:28], []byte{0x52, 0x54, 0x00, 0xaa, 0xbb, 0xcc})
	copy(arpReq[28:32], guestIP[:])
	copy(arpReq[38:42], gwIP[:])
	var hdr [4]byte
	binary.BigEndian.PutUint32(hdr[:], uint32(len(arpReq)))
	_, _ = guestWire.Write(hdr[:])
	_, _ = guestWire.Write(arpReq)
	select {
	case rep := <-rawRx:
		if binary.BigEndian.Uint16(rep[20:22]) != 2 || !bytes.Equal(rep[22:28], gwMAC[:]) {
			t.Fatalf("unexpected ARP reply: %x", rep)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("ARP timeout")
	}

	// TEST B: DHCPv4 DISCOVER -> OFFER assigning 10.0.2.15
	dhcpDisc := make([]byte, 244)
	dhcpDisc[0], dhcpDisc[1], dhcpDisc[2] = 1, 1, 6
	copy(dhcpDisc[4:8], []byte{0xde, 0xad, 0xbe, 0xef})
	copy(dhcpDisc[28:34], []byte{0x52, 0x54, 0x00, 0xaa, 0xbb, 0xcc})
	dhcpDisc[236], dhcpDisc[237], dhcpDisc[238], dhcpDisc[239] = 99, 130, 83, 99
	dhcpDisc[240], dhcpDisc[241], dhcpDisc[242], dhcpDisc[243] = 53, 1, 1, 255
	dhcpFrame := buildUDPEtherFrame([]byte{0xff, 0xff, 0xff, 0xff, 0xff, 0xff}, []byte{0x52, 0x54, 0x00, 0xaa, 0xbb, 0xcc}, [4]byte{0, 0, 0, 0}, [4]byte{255, 255, 255, 255}, 68, 67, dhcpDisc)
	binary.BigEndian.PutUint32(hdr[:], uint32(len(dhcpFrame)))
	_, _ = guestWire.Write(hdr[:])
	_, _ = guestWire.Write(dhcpFrame)
	select {
	case rep := <-rawRx:
		bootp := rep[14+20+8:]
		if !bytes.Equal(bootp[16:20], guestIP[:]) {
			t.Fatalf("DHCP OFFER wrong yiaddr: %v", bootp[16:20])
		}
	case <-time.After(2 * time.Second):
		t.Fatal("DHCP OFFER timeout")
	}

	// TEST C: External TCP -> strictly routed through SOCKS5 CONNECT
	extTCP, err := gonet.DialTCP(guestStack, tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4([4]byte{93, 184, 216, 34}), Port: 443}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatalf("external TCP dial failed: %v", err)
	}
	_, _ = extTCP.Write([]byte("HELLO-CODEX-STREAM"))
	_ = extTCP.SetReadDeadline(time.Now().Add(3 * time.Second))
	buf := make([]byte, 256)
	n, err := extTCP.Read(buf)
	if err != nil || string(buf[:n]) != "SOCKS5-TCP:93.184.216.34:HELLO-CODEX-STREAM" {
		t.Fatalf("unexpected external TCP response: %q err=%v", string(buf[:n]), err)
	}
	_ = extTCP.Close()

	// TEST D: External UDP/QUIC (UDP/443) -> strictly routed through SOCKS5 UDP ASSOCIATE
	extUDP, err := gonet.DialUDP(guestStack, nil, &tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4([4]byte{142, 250, 190, 78}), Port: 443}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatalf("external UDP dial failed: %v", err)
	}
	_, _ = extUDP.Write([]byte("QUIC-INITIAL-PKT"))
	_ = extUDP.SetReadDeadline(time.Now().Add(3 * time.Second))
	n, err = extUDP.Read(buf)
	if err != nil || string(buf[:n]) != "SOCKS5-UDP:QUIC-INITIAL-PKT" {
		t.Fatalf("unexpected external UDP response: %q err=%v", string(buf[:n]), err)
	}
	_ = extUDP.Close()

	// TEST E: DNS to 10.0.2.3:53 AND hardcoded 8.8.8.8:53 -> both intercepted & resolved via SOCKS5 TCP DNS
	dnsQuery := []byte{0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0, 7, 'e', 'x', 'a', 'm', 'p', 'l', 'e', 3, 'c', 'o', 'm', 0, 0, 1, 0, 1}
	for _, dnsTarget := range [][4]byte{dnsIP, {8, 8, 8, 8}} {
		dc, err := gonet.DialUDP(guestStack, nil, &tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4(dnsTarget), Port: 53}, ipv4.ProtocolNumber)
		if err != nil {
			t.Fatalf("DNS dial %v: %v", dnsTarget, err)
		}
		_, _ = dc.Write(dnsQuery)
		_ = dc.SetReadDeadline(time.Now().Add(3 * time.Second))
		n, err = dc.Read(buf)
		_ = dc.Close()
		if err != nil || !bytes.Contains(buf[:n], []byte("PROXYDNS-")) {
			t.Fatalf("DNS %v did not route through proxy: %q err=%v", dnsTarget, string(buf[:n]), err)
		}
	}

	// TEST F: Local Host TCP & UDP (10.0.2.2) -> direct 127.0.0.1 WITHOUT proxy
	locTCP, err := gonet.DialTCP(guestStack, tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4(gwIP), Port: localTCPPort}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatalf("local TCP 10.0.2.2 failed: %v", err)
	}
	_, _ = locTCP.Write([]byte("SVTRANSFER"))
	_ = locTCP.SetReadDeadline(time.Now().Add(3 * time.Second))
	n, err = locTCP.Read(buf)
	_ = locTCP.Close()
	if err != nil || string(buf[:n]) != "HOST-LOCAL-TCP:SVTRANSFER" {
		t.Fatalf("local TCP mismatch: %q err=%v", string(buf[:n]), err)
	}

	locUDP, err := gonet.DialUDP(guestStack, nil, &tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4(gwIP), Port: localUDPPort}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatalf("local UDP 10.0.2.2 failed: %v", err)
	}
	_, _ = locUDP.Write([]byte("SVMIDI"))
	_ = locUDP.SetReadDeadline(time.Now().Add(3 * time.Second))
	n, err = locUDP.Read(buf)
	_ = locUDP.Close()
	if err != nil || string(buf[:n]) != "HOST-LOCAL-UDP:SVMIDI" {
		t.Fatalf("local UDP mismatch: %q err=%v", string(buf[:n]), err)
	}

	// TEST G: FAIL-CLOSED KILL-SWITCH when host proxy shuts down!
	mockProxy.Close()
	gw.probeOnce()
	snapDown := gw.Snapshot()
	if snapDown.State != "blocked_proxy_down" {
		t.Fatalf("expected blocked_proxy_down, got %s", snapDown.State)
	}
	// External TCP MUST fail immediately (RST / error)
	if _, err := gonet.DialTCP(guestStack, tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4([4]byte{1, 1, 1, 1}), Port: 80}, ipv4.ProtocolNumber); err == nil {
		t.Fatal("FAIL-CLOSED VIOLATION: external TCP succeeded while proxy was down!")
	}
	// DNS MUST return SERVFAIL (rcode=2)
	dcDown, _ := gonet.DialUDP(guestStack, nil, &tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4(dnsIP), Port: 53}, ipv4.ProtocolNumber)
	_, _ = dcDown.Write(dnsQuery)
	_ = dcDown.SetReadDeadline(time.Now().Add(2 * time.Second))
	n, err = dcDown.Read(buf)
	_ = dcDown.Close()
	if err != nil || n < 4 || (buf[3]&0x0f) != 2 {
		t.Fatalf("expected DNS SERVFAIL while proxy down, got n=%d rcode=%d err=%v", n, buf[3]&0x0f, err)
	}
	// Local host 10.0.2.2 MUST STILL WORK while proxy is down!
	locStill, err := gonet.DialTCP(guestStack, tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4(gwIP), Port: localTCPPort}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatalf("local host 10.0.2.2 broke during proxy outage: %v", err)
	}
	_, _ = locStill.Write([]byte("STILL-ALIVE"))
	_ = locStill.SetReadDeadline(time.Now().Add(2 * time.Second))
	n, err = locStill.Read(buf)
	_ = locStill.Close()
	if err != nil || string(buf[:n]) != "HOST-LOCAL-TCP:STILL-ALIVE" {
		t.Fatalf("local TCP during outage mismatch: %q err=%v", string(buf[:n]), err)
	}

	// TEST H: AUTOMATIC RECOVERY when host proxy restarts on the same port!
	mockProxy2 := startMockSocks5(t, proxyAddr)
	defer mockProxy2.Close()
	gw.probeOnce()
	snapUp := gw.Snapshot()
	if snapUp.State != "connected" {
		t.Fatalf("expected automatic recovery to connected, got %s", snapUp.State)
	}
	extRec, err := gonet.DialTCP(guestStack, tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4([4]byte{1, 1, 1, 1}), Port: 443}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatalf("external TCP failed after proxy recovery: %v", err)
	}
	_, _ = extRec.Write([]byte("RECOVERED"))
	_ = extRec.SetReadDeadline(time.Now().Add(3 * time.Second))
	n, err = extRec.Read(buf)
	_ = extRec.Close()
	if err != nil || string(buf[:n]) != "SOCKS5-TCP:1.1.1.1:RECOVERED" {
		t.Fatalf("recovery TCP mismatch: %q err=%v", string(buf[:n]), err)
	}
	t.Logf("E2E PASS: tcp=%d udp=%d dns=%d local=%d blocked=%d", snapUp.TotalTCP, snapUp.TotalUDP, snapUp.TotalDNS, snapUp.TotalLocal, snapUp.BlockedTotal)
}
