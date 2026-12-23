package main

import (
	"encoding/binary"
	"net"
)

const (
	etherTypeIPv4 = 0x0800
	etherTypeARP  = 0x0806
)

var (
	gwMAC      = [6]byte{0x52, 0x55, 0x0a, 0x00, 0x02, 0x02}
	guestIP    = [4]byte{10, 0, 2, 15}
	gwIP       = [4]byte{10, 0, 2, 2}
	dnsIP      = [4]byte{10, 0, 2, 3}
	subnetMask = [4]byte{255, 255, 255, 0}
	bcastIP    = [4]byte{10, 0, 2, 255}
)

// handleARP answers ARP requests for 10.0.2.2 (gateway) and 10.0.2.3 (DNS) with gwMAC.
func handleARP(frame []byte) []byte {
	if len(frame) < 42 {
		return nil
	}
	arp := frame[14:]
	hwType := binary.BigEndian.Uint16(arp[0:2])
	protoType := binary.BigEndian.Uint16(arp[2:4])
	hwLen := arp[4]
	protoLen := arp[5]
	op := binary.BigEndian.Uint16(arp[6:8])
	if hwType != 1 || protoType != etherTypeIPv4 || hwLen != 6 || protoLen != 4 || op != 1 {
		return nil
	}
	var targetIP [4]byte
	copy(targetIP[:], arp[24:28])
	if targetIP != gwIP && targetIP != dnsIP {
		return nil
	}

	reply := make([]byte, 42)
	// Ethernet header: dst=senderMAC, src=gwMAC, type=ARP
	copy(reply[0:6], arp[8:14])
	copy(reply[6:12], gwMAC[:])
	binary.BigEndian.PutUint16(reply[12:14], etherTypeARP)
	// ARP payload
	binary.BigEndian.PutUint16(reply[14:16], 1)
	binary.BigEndian.PutUint16(reply[16:18], etherTypeIPv4)
	reply[18] = 6
	reply[19] = 4
	binary.BigEndian.PutUint16(reply[20:22], 2) // ARP Reply
	copy(reply[22:28], gwMAC[:])
	copy(reply[28:32], targetIP[:])
	copy(reply[32:38], arp[8:14])
	copy(reply[38:42], arp[14:18])
	return reply
}

// maybeHandleDHCP intercepts DHCPv4 client packets (IPv4 UDP 68 -> 67) and returns a complete Ethernet reply frame.
func maybeHandleDHCP(frame []byte) ([]byte, bool) {
	if len(frame) < 14+20+8+240 {
		return nil, false
	}
	if binary.BigEndian.Uint16(frame[12:14]) != etherTypeIPv4 {
		return nil, false
	}
	ip := frame[14:]
	ihl := int(ip[0]&0x0f) * 4
	if ihl < 20 || len(ip) < ihl+8 || ip[9] != 17 {
		return nil, false
	}
	udp := ip[ihl:]
	srcPort := binary.BigEndian.Uint16(udp[0:2])
	dstPort := binary.BigEndian.Uint16(udp[2:4])
	if dstPort != 67 || srcPort != 68 {
		return nil, false
	}
	bootp := udp[8:]
	if len(bootp) < 240 || bootp[0] != 1 {
		return nil, true
	}
	// Verify DHCP magic cookie 99.130.83.99
	if bootp[236] != 99 || bootp[237] != 130 || bootp[238] != 83 || bootp[239] != 99 {
		return nil, true
	}

	var msgType byte
	opts := bootp[240:]
	for i := 0; i < len(opts); {
		code := opts[i]
		if code == 255 {
			break
		}
		if code == 0 {
			i++
			continue
		}
		if i+1 >= len(opts) {
			break
		}
		l := int(opts[i+1])
		if i+2+l > len(opts) {
			break
		}
		if code == 53 && l >= 1 {
			msgType = opts[i+2]
		}
		i += 2 + l
	}

	var replyType byte
	switch msgType {
	case 1: // DISCOVER
		replyType = 2 // OFFER
	case 3: // REQUEST
		replyType = 5 // ACK
	case 8: // INFORM
		replyType = 5 // ACK
	default:
		return nil, true
	}

	resp := make([]byte, 300)
	resp[0] = 2 // BOOTREPLY
	resp[1] = 1 // Ethernet
	resp[2] = 6 // MAC len
	copy(resp[4:8], bootp[4:8])     // xid
	copy(resp[10:12], bootp[10:12]) // flags
	if msgType != 8 {
		copy(resp[16:20], guestIP[:]) // yiaddr
	}
	copy(resp[20:24], gwIP[:])        // siaddr
	copy(resp[28:44], bootp[28:44])   // chaddr
	resp[236], resp[237], resp[238], resp[239] = 99, 130, 83, 99

	p := 240
	putOpt := func(code byte, val []byte) {
		resp[p] = code
		resp[p+1] = byte(len(val))
		copy(resp[p+2:], val)
		p += 2 + len(val)
	}
	putOpt(53, []byte{replyType})
	putOpt(54, gwIP[:])
	putOpt(1, subnetMask[:])
	putOpt(3, gwIP[:])
	putOpt(6, dnsIP[:])
	putOpt(28, bcastIP[:])
	putOpt(26, []byte{0x05, 0xdc}) // MTU 1500
	if msgType != 8 {
		putOpt(51, []byte{0x00, 0x01, 0x51, 0x80}) // 86400s lease
	}
	resp[p] = 255
	p++
	resp = resp[:p]

	// Determine reply Ethernet/IP destination (broadcast if requested or ciaddr==0)
	flags := binary.BigEndian.Uint16(bootp[10:12])
	dstMAC := make([]byte, 6)
	var dstIPBytes [4]byte
	if (flags&0x8000) != 0 || (bootp[12] == 0 && bootp[13] == 0 && bootp[14] == 0 && bootp[15] == 0) {
		copy(dstMAC, []byte{0xff, 0xff, 0xff, 0xff, 0xff, 0xff})
		dstIPBytes = [4]byte{255, 255, 255, 255}
	} else {
		copy(dstMAC, frame[6:12])
		copy(dstIPBytes[:], bootp[12:16])
	}

	return buildUDPEtherFrame(dstMAC, gwMAC[:], gwIP, dstIPBytes, 67, 68, resp), true
}

func ipChecksum(b []byte) uint16 {
	var sum uint32
	for i := 0; i+1 < len(b); i += 2 {
		sum += uint32(binary.BigEndian.Uint16(b[i : i+2]))
	}
	if len(b)%2 == 1 {
		sum += uint32(b[len(b)-1]) << 8
	}
	for (sum >> 16) != 0 {
		sum = (sum & 0xffff) + (sum >> 16)
	}
	return ^uint16(sum)
}

func buildUDPEtherFrame(dstMAC, srcMAC []byte, srcIP, dstIP [4]byte, srcPort, dstPort uint16, payload []byte) []byte {
	udpLen := 8 + len(payload)
	ipLen := 20 + udpLen
	frame := make([]byte, 14+ipLen)
	copy(frame[0:6], dstMAC)
	copy(frame[6:12], srcMAC)
	binary.BigEndian.PutUint16(frame[12:14], etherTypeIPv4)

	ip := frame[14:]
	ip[0] = 0x45
	binary.BigEndian.PutUint16(ip[2:4], uint16(ipLen))
	binary.BigEndian.PutUint16(ip[4:6], 0x1234)
	ip[8] = 64
	ip[9] = 17 // UDP
	copy(ip[12:16], srcIP[:])
	copy(ip[16:20], dstIP[:])
	binary.BigEndian.PutUint16(ip[10:12], ipChecksum(ip[:20]))

	udp := ip[20:]
	binary.BigEndian.PutUint16(udp[0:2], srcPort)
	binary.BigEndian.PutUint16(udp[2:4], dstPort)
	binary.BigEndian.PutUint16(udp[4:6], uint16(udpLen))
	copy(udp[8:], payload)
	// UDP checksum (IPv4 pseudo-header)
	var sum uint32
	sum += uint32(binary.BigEndian.Uint16(srcIP[0:2])) + uint32(binary.BigEndian.Uint16(srcIP[2:4]))
	sum += uint32(binary.BigEndian.Uint16(dstIP[0:2])) + uint32(binary.BigEndian.Uint16(dstIP[2:4]))
	sum += 17 + uint32(udpLen)
	for i := 0; i+1 < len(udp); i += 2 {
		sum += uint32(binary.BigEndian.Uint16(udp[i : i+2]))
	}
	if len(udp)%2 == 1 {
		sum += uint32(udp[len(udp)-1]) << 8
	}
	for (sum >> 16) != 0 {
		sum = (sum & 0xffff) + (sum >> 16)
	}
	cs := ^uint16(sum)
	if cs == 0 {
		cs = 0xffff
	}
	binary.BigEndian.PutUint16(udp[6:8], cs)
	return frame
}

func isPrivateOrSpecialIP(ip net.IP) bool {
	ip4 := ip.To4()
	if ip4 == nil {
		return true
	}
	// Loopback 127.0.0.0/8, Unspecified 0.0.0.0/8, Link-Local 169.254.0.0/16, Multicast 224.0.0.0/4, Broadcast 255.255.255.255
	if ip4[0] == 0 || ip4[0] == 127 || (ip4[0] == 169 && ip4[1] == 254) || ip4[0] >= 224 {
		return true
	}
	return false
}
