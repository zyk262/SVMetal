package main

import (
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"time"
)

// probeSocks5 performs a lightweight RFC 1928 greeting check against a local SOCKS5 proxy.
func probeSocks5(addr string, timeout time.Duration) bool {
	conn, err := net.DialTimeout("tcp", addr, timeout)
	if err != nil {
		return false
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(timeout))
	if _, err := conn.Write([]byte{0x05, 0x01, 0x00}); err != nil {
		return false
	}
	var resp [2]byte
	if _, err := io.ReadFull(conn, resp[:]); err != nil {
		return false
	}
	return resp[0] == 0x05 && resp[1] == 0x00
}

// probeSocks5Outbound verifies that a listening SOCKS5 port actually has a live outbound
// (rejecting idle/zombie helper ports that accept greeting 05 00 then EOF on CONNECT/DNS).
func probeSocks5Outbound(addr string, timeout time.Duration) bool {
	// Minimal RFC 1035 A query for "api.openai.com" (txid=0x5356)
	q := []byte{
		0x53, 0x56, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
		0x03, 'a', 'p', 'i', 0x06, 'o', 'p', 'e', 'n', 'a', 'i', 0x03, 'c', 'o', 'm', 0x00,
		0x00, 0x01, 0x00, 0x01,
	}
	ans, err := queryDNSOverSocks5TCP(addr, net.IPv4(1, 1, 1, 1), q, timeout)
	if err != nil || len(ans) < 12 {
		return false
	}
	return (ans[3] & 0x0f) == 0
}

// dialSocks5TCP connects to dstIP:dstPort strictly through the specified SOCKS5 proxy (no direct fallback).
func dialSocks5TCP(proxyAddr string, dstIP net.IP, dstPort uint16, timeout time.Duration) (net.Conn, error) {
	ip4 := dstIP.To4()
	if ip4 == nil {
		return nil, errors.New("only IPv4 supported")
	}
	conn, err := net.DialTimeout("tcp", proxyAddr, timeout)
	if err != nil {
		return nil, err
	}
	if tc, ok := conn.(*net.TCPConn); ok {
		_ = tc.SetNoDelay(true)
		_ = tc.SetKeepAlive(true)
		_ = tc.SetKeepAlivePeriod(30 * time.Second)
	}
	_ = conn.SetDeadline(time.Now().Add(timeout))

	// 1. Greeting
	if _, err := conn.Write([]byte{0x05, 0x01, 0x00}); err != nil {
		conn.Close()
		return nil, err
	}
	var greet [2]byte
	if _, err := io.ReadFull(conn, greet[:]); err != nil {
		conn.Close()
		return nil, err
	}
	if greet[0] != 0x05 || greet[1] != 0x00 {
		conn.Close()
		return nil, fmt.Errorf("socks5 auth rejected: %x", greet)
	}

	// 2. CONNECT request (IPv4)
	req := make([]byte, 10)
	req[0] = 0x05
	req[1] = 0x01 // CONNECT
	req[2] = 0x00
	req[3] = 0x01 // IPv4
	copy(req[4:8], ip4)
	binary.BigEndian.PutUint16(req[8:10], dstPort)
	if _, err := conn.Write(req); err != nil {
		conn.Close()
		return nil, err
	}

	if _, _, err := readSocks5Reply(conn); err != nil {
		conn.Close()
		return nil, err
	}
	// Clear handshake deadline so long-lived streams (Codex CLI / WebSocket / HTTP2 / SSH) never drop!
	_ = conn.SetDeadline(time.Time{})
	return conn, nil
}

// readSocks5Reply reads an RFC 1928 reply and returns the bound address/port.
func readSocks5Reply(r io.Reader) (net.IP, uint16, error) {
	var hdr [4]byte
	if _, err := io.ReadFull(r, hdr[:]); err != nil {
		return nil, 0, err
	}
	if hdr[0] != 0x05 {
		return nil, 0, fmt.Errorf("bad socks5 ver %d", hdr[0])
	}
	if hdr[1] != 0x00 {
		return nil, 0, fmt.Errorf("socks5 rep error %d", hdr[1])
	}
	var ip net.IP
	switch hdr[3] {
	case 0x01: // IPv4
		var b [4]byte
		if _, err := io.ReadFull(r, b[:]); err != nil {
			return nil, 0, err
		}
		ip = net.IP(b[:])
	case 0x03: // Domain
		var l [1]byte
		if _, err := io.ReadFull(r, l[:]); err != nil {
			return nil, 0, err
		}
		buf := make([]byte, l[0])
		if _, err := io.ReadFull(r, buf); err != nil {
			return nil, 0, err
		}
		ip = net.IPv4(127, 0, 0, 1)
	case 0x04: // IPv6
		var b [16]byte
		if _, err := io.ReadFull(r, b[:]); err != nil {
			return nil, 0, err
		}
		ip = net.IP(b[:])
	default:
		return nil, 0, fmt.Errorf("unknown socks5 atyp %d", hdr[3])
	}
	var pb [2]byte
	if _, err := io.ReadFull(r, pb[:]); err != nil {
		return nil, 0, err
	}
	return ip, binary.BigEndian.Uint16(pb[:]), nil
}

// socks5UDPAssoc establishes an RFC 1928 UDP ASSOCIATE relay session through the host proxy.
type socks5UDPSession struct {
	ctrlConn  net.Conn
	udpConn   *net.UDPConn
	relayAddr *net.UDPAddr
}

func dialSocks5UDP(proxyAddr string, timeout time.Duration) (*socks5UDPSession, error) {
	ctrl, err := net.DialTimeout("tcp", proxyAddr, timeout)
	if err != nil {
		return nil, err
	}
	if tc, ok := ctrl.(*net.TCPConn); ok {
		_ = tc.SetKeepAlive(true)
		_ = tc.SetKeepAlivePeriod(30 * time.Second)
	}
	_ = ctrl.SetDeadline(time.Now().Add(timeout))
	if _, err := ctrl.Write([]byte{0x05, 0x01, 0x00}); err != nil {
		ctrl.Close()
		return nil, err
	}
	var greet [2]byte
	if _, err := io.ReadFull(ctrl, greet[:]); err != nil {
		ctrl.Close()
		return nil, err
	}
	if greet[0] != 0x05 || greet[1] != 0x00 {
		ctrl.Close()
		return nil, fmt.Errorf("socks5 udp auth rejected: %x", greet)
	}
	// CMD=0x03 (UDP ASSOCIATE), 0.0.0.0:0
	req := []byte{0x05, 0x03, 0x00, 0x01, 0, 0, 0, 0, 0, 0}
	if _, err := ctrl.Write(req); err != nil {
		ctrl.Close()
		return nil, err
	}
	rip, rport, err := readSocks5Reply(ctrl)
	if err != nil {
		ctrl.Close()
		return nil, err
	}
	_ = ctrl.SetDeadline(time.Time{})

	// If proxy returned 0.0.0.0 or ::, use the proxy's TCP host IP (always 127.0.0.1)
	if rip == nil || rip.IsUnspecified() || rip.To4() == nil {
		pHost, _, _ := net.SplitHostPort(proxyAddr)
		rip = net.ParseIP(pHost)
		if rip == nil {
			rip = net.IPv4(127, 0, 0, 1)
		}
	}
	relayAddr := &net.UDPAddr{IP: rip, Port: int(rport)}
	udpConn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
	if err != nil {
		ctrl.Close()
		return nil, err
	}
	return &socks5UDPSession{
		ctrlConn:  ctrl,
		udpConn:   udpConn,
		relayAddr: relayAddr,
	}, nil
}

func (s *socks5UDPSession) SendTo(dstIP net.IP, dstPort uint16, payload []byte) error {
	ip4 := dstIP.To4()
	if ip4 == nil {
		return errors.New("only IPv4 UDP supported")
	}
	pkt := make([]byte, 10+len(payload))
	pkt[3] = 0x01 // IPv4
	copy(pkt[4:8], ip4)
	binary.BigEndian.PutUint16(pkt[8:10], dstPort)
	copy(pkt[10:], payload)
	_, err := s.udpConn.WriteToUDP(pkt, s.relayAddr)
	return err
}

func (s *socks5UDPSession) RecvFrom(buf []byte, timeout time.Duration) (net.IP, uint16, []byte, error) {
	_ = s.udpConn.SetReadDeadline(time.Now().Add(timeout))
	n, _, err := s.udpConn.ReadFromUDP(buf)
	if err != nil {
		return nil, 0, nil, err
	}
	if n < 10 || buf[2] != 0x00 {
		return nil, 0, nil, errors.New("invalid/fragmented socks5 udp packet")
	}
	switch buf[3] {
	case 0x01: // IPv4
		if n < 10 {
			return nil, 0, nil, errors.New("short socks5 ipv4 udp")
		}
		ip := make(net.IP, 4)
		copy(ip, buf[4:8])
		port := binary.BigEndian.Uint16(buf[8:10])
		return ip, port, buf[10:n], nil
	case 0x03: // Domain
		if n < 7 {
			return nil, 0, nil, errors.New("short socks5 domain udp")
		}
		dlen := int(buf[4])
		if n < 7+dlen {
			return nil, 0, nil, errors.New("truncated socks5 domain udp")
		}
		port := binary.BigEndian.Uint16(buf[5+dlen : 7+dlen])
		return net.IPv4(127, 0, 0, 1), port, buf[7+dlen : n], nil
	case 0x04: // IPv6
		if n < 22 {
			return nil, 0, nil, errors.New("short socks5 ipv6 udp")
		}
		ip := make(net.IP, 16)
		copy(ip, buf[4:20])
		port := binary.BigEndian.Uint16(buf[20:22])
		return ip, port, buf[22:n], nil
	default:
		return nil, 0, nil, fmt.Errorf("unsupported socks5 udp atyp %d", buf[3])
	}
}

func (s *socks5UDPSession) Close() {
	if s.udpConn != nil {
		_ = s.udpConn.Close()
	}
	if s.ctrlConn != nil {
		_ = s.ctrlConn.Close()
	}
}

// queryDNSOverSocks5TCP resolves a raw DNS wire query strictly over SOCKS5 TCP (RFC 1035),
// working identically on both v2rayN (sing-box) and Clash Verge Rev with zero direct DNS leak.
func queryDNSOverSocks5TCP(proxyAddr string, upstreamDNS net.IP, query []byte, timeout time.Duration) ([]byte, error) {
	conn, err := dialSocks5TCP(proxyAddr, upstreamDNS, 53, timeout)
	if err != nil {
		return nil, err
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(timeout))

	framed := make([]byte, 2+len(query))
	binary.BigEndian.PutUint16(framed[0:2], uint16(len(query)))
	copy(framed[2:], query)
	if _, err := conn.Write(framed); err != nil {
		return nil, err
	}
	var lenBuf [2]byte
	if _, err := io.ReadFull(conn, lenBuf[:]); err != nil {
		return nil, err
	}
	respLen := int(binary.BigEndian.Uint16(lenBuf[:]))
	if respLen <= 0 || respLen > 65535 {
		return nil, fmt.Errorf("invalid tcp dns response length %d", respLen)
	}
	resp := make([]byte, respLen)
	if _, err := io.ReadFull(conn, resp); err != nil {
		return nil, err
	}
	return resp, nil
}

// buildDNSServFail crafts a standard SERVFAIL (RCODE=2) reply so macOS fails fast when proxy is down.
func buildDNSServFail(query []byte) []byte {
	if len(query) < 12 {
		return nil
	}
	resp := make([]byte, len(query))
	copy(resp, query)
	resp[2] = (query[2] & 0x01) | 0x80 // QR=1, preserve RD
	resp[3] = 0x82                     // RA=1, RCODE=2 (SERVFAIL)
	resp[6], resp[7] = 0, 0            // ANCOUNT=0
	resp[8], resp[9] = 0, 0            // NSCOUNT=0
	resp[10], resp[11] = 0, 0          // ARCOUNT=0
	return resp
}
