package main

import (
	"crypto/tls"
	"encoding/binary"
	"fmt"
	"net"
	"os"
	"testing"
	"time"

	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
)

func buildRealDNSQuery(domain string, txID uint16) []byte {
	pkt := make([]byte, 12)
	binary.BigEndian.PutUint16(pkt[0:2], txID)
	binary.BigEndian.PutUint16(pkt[2:4], 0x0100) // RD=1
	binary.BigEndian.PutUint16(pkt[4:6], 1)      // QDCOUNT=1
	start := 0
	for i := 0; i <= len(domain); i++ {
		if i == len(domain) || domain[i] == '.' {
			lbl := domain[start:i]
			pkt = append(pkt, byte(len(lbl)))
			pkt = append(pkt, lbl...)
			start = i + 1
		}
	}
	pkt = append(pkt, 0x00, 0x00, 0x01, 0x00, 0x01) // QTYPE=A, QCLASS=IN
	return pkt
}

// TestLiveHostProxySmoke verifies real-world DNS, HTTPS TLS (TCP), and UDP/QUIC via the host's running v2rayN / Clash Verge Rev.
// Opt-in via SVMETAL_LIVE_PROXY_TEST=1 so standard CI stays offline.
func TestLiveHostProxySmoke(t *testing.T) {
	if os.Getenv("SVMETAL_LIVE_PROXY_TEST") != "1" {
		t.Skip("set SVMETAL_LIVE_PROXY_TEST=1 to run against live host v2rayN / Clash Verge Rev")
	}

	endpoints := []proxyCandidate{
		{Name: "v2rayN", Addr: "127.0.0.1:10808"},
		{Name: "Clash Verge Rev", Addr: "127.0.0.1:7897"},
	}

	for _, ep := range endpoints {
		if !probeSocks5(ep.Addr, 1500*time.Millisecond) {
			t.Logf("SKIP %s (%s): not running", ep.Name, ep.Addr)
			continue
		}
		// Verify proxy actually has an active outbound node before testing (skip idle helper ports)
		if _, derr := queryDNSOverSocks5TCP(ep.Addr, net.IPv4(1, 1, 1, 1), buildRealDNSQuery("api.openai.com", 0x1111), 3*time.Second); derr != nil {
			t.Logf("SKIP %s (%s): SOCKS5 port listening but no active outbound node for external domains (%v)", ep.Name, ep.Addr, derr)
			continue
		}
		t.Run(ep.Name, func(t *testing.T) {
			gw, err := newGateway([]proxyCandidate{ep}, "", "")
			if err != nil {
				t.Fatalf("newGateway: %v", err)
			}
			defer gw.Close()
			ln, err := net.Listen("tcp4", "127.0.0.1:0")
			if err != nil {
				t.Fatalf("listen: %v", err)
			}
			defer ln.Close()
			go func() {
				c, err := ln.Accept()
				if err == nil {
					gw.ServeQEMUConn(c)
				}
			}()

			guestStack, guestWire, _ := connectSimulatedGuest(t, ln.Addr().String())
			defer guestWire.Close()
			defer guestStack.Close()

			// 1. Live DNS via 10.0.2.3:53 (through SOCKS5 TCP DNS)
			dnsConn, err := gonet.DialUDP(guestStack, nil, &tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4(dnsIP), Port: 53}, ipv4.ProtocolNumber)
			if err != nil {
				t.Fatalf("DialUDP 10.0.2.3:53: %v", err)
			}
			_ = dnsConn.SetDeadline(time.Now().Add(8 * time.Second))
			if _, err := dnsConn.Write(buildRealDNSQuery("api.openai.com", 0x4242)); err != nil {
				t.Fatalf("DNS write: %v", err)
			}
			buf := make([]byte, 1500)
			n, err := dnsConn.Read(buf)
			dnsConn.Close()
			if err != nil || n < 24 || buf[0] != 0x42 || buf[1] != 0x42 || (buf[3]&0x0f) != 0 {
				t.Fatalf("%s live DNS api.openai.com failed: err=%v n=%d rcode=%d", ep.Name, err, n, buf[3]&0x0f)
			}
			t.Logf("[%s] Live DNS api.openai.com via 10.0.2.3:53 PASS (%d bytes, RCODE=0)", ep.Name, n)

			// 2. Live HTTPS TLS handshake to 1.1.1.1:443 (Cloudflare) via transparent TCP -> SOCKS5 CONNECT
			tcpConn, err := gonet.DialTCP(guestStack, tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4([4]byte{1, 1, 1, 1}), Port: 443}, ipv4.ProtocolNumber)
			if err != nil {
				t.Fatalf("%s DialTCP 1.1.1.1:443: %v", ep.Name, err)
			}
			_ = tcpConn.SetDeadline(time.Now().Add(10 * time.Second))
			tlsConn := tls.Client(tcpConn, &tls.Config{ServerName: "cloudflare.com"})
			if err := tlsConn.Handshake(); err != nil {
				tcpConn.Close()
				t.Fatalf("%s TLS handshake 1.1.1.1:443 failed: %v", ep.Name, err)
			}
			cs := tlsConn.ConnectionState()
			tlsConn.Close()
			t.Logf("[%s] Live HTTPS TLS 1.1.1.1:443 (SNI=cloudflare.com) PASS (TLS=0x%x, CN=%s)", ep.Name, cs.Version, cs.PeerCertificates[0].Subject.CommonName)

			// 3. Live non-DNS UDP test (NTP 162.159.200.1:123 via SOCKS5 UDP ASSOCIATE) on v2rayN
			if ep.Name == "v2rayN" {
				ntpConn, err := gonet.DialUDP(guestStack, nil, &tcpip.FullAddress{NIC: 1, Addr: tcpip.AddrFrom4([4]byte{162, 159, 200, 1}), Port: 123}, ipv4.ProtocolNumber)
				if err != nil {
					t.Fatalf("DialUDP NTP: %v", err)
				}
				_ = ntpConn.SetDeadline(time.Now().Add(8 * time.Second))
				ntpReq := make([]byte, 48)
				ntpReq[0] = 0x1b // LI=0, VN=3, Mode=3 (client)
				if _, err := ntpConn.Write(ntpReq); err != nil {
					ntpConn.Close()
					t.Fatalf("NTP write: %v", err)
				}
				nn, err := ntpConn.Read(buf)
				ntpConn.Close()
				if err != nil || nn < 48 {
					t.Fatalf("[%s] Live external UDP (NTP 162.159.200.1:123) via SOCKS5 UDP ASSOCIATE failed: err=%v n=%d", ep.Name, err, nn)
				}
				t.Logf("[%s] Live external UDP (NTP 162.159.200.1:123) via SOCKS5 UDP ASSOCIATE PASS (%d bytes)", ep.Name, nn)
			}

			snap := gw.Snapshot()
			t.Logf("[%s] Snapshot: state=%s tcp=%d udp=%d dns=%d blocked=%d tx=%d rx=%d",
				ep.Name, snap.State, snap.TotalTCP, snap.TotalUDP, snap.TotalDNS, snap.BlockedTotal, snap.TxBytes, snap.RxBytes)
			if snap.BlockedTotal != 0 {
				t.Fatalf("unexpected blocked count: %d (%s)", snap.BlockedTotal, fmt.Sprintf("%+v", snap))
			}
		})
	}
}
