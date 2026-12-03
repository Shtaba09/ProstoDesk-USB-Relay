package main

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"regexp"
	"strings"
	"time"
)

type Device interface {
	Write([]byte) (int, error)
	Read(int, time.Duration) ([]byte, error)
	ID1284() (string, error)
	Path() string
	Close() error
}

type DeviceInfo struct {
	Path         string
	ID1284       string
	Manufacturer string
	Model        string
	Commands     string
}

func parse1284(s string) DeviceInfo {
	out := DeviceInfo{ID1284: s}
	for _, part := range strings.Split(s, ";") {
		kv := strings.SplitN(part, ":", 2)
		if len(kv) != 2 {
			continue
		}
		k := strings.ToUpper(strings.TrimSpace(kv[0]))
		v := strings.TrimSpace(kv[1])
		switch k {
		case "MFG", "MANUFACTURER":
			out.Manufacturer = v
		case "MDL", "MODEL":
			out.Model = v
		case "CMD", "COMMAND SET":
			out.Commands = v
		}
	}
	return out
}

func encodeFactory(rkey uint16, letter byte, payload []byte) []byte {
	head := make([]byte, 5)
	binary.LittleEndian.PutUint16(head[0:2], rkey)
	head[2] = letter
	head[3] = ^letter
	head[4] = ((letter >> 1) & 0x7f) | ((letter << 7) & 0x80)
	body := append(head, payload...)
	out := make([]byte, 4+len(body))
	out[0] = '|'
	out[1] = '|'
	binary.LittleEndian.PutUint16(out[2:4], uint16(len(body)))
	copy(out[4:], body)
	return out
}

func encodeRead(rkey uint16, addr int) []byte {
	p := []byte{byte(addr), byte(addr >> 8)}
	return encodeFactory(rkey, 'A', p)
}
func shiftedKey(s string) []byte {
	b := []byte(s)
	for i := range b {
		if b[i] != 0 {
			b[i]++
		}
	}
	return b
}
func encodeWrite(rkey uint16, wkey string, addr, value int) []byte {
	p := []byte{byte(addr), byte(addr >> 8), byte(value)}
	p = append(p, shiftedKey(wkey)...)
	return encodeFactory(rkey, 'B', p)
}

var eeRe = regexp.MustCompile(`(?i)EE:([0-9A-F]{6})`)

func parseEE(reply []byte, addr int) (int, bool) {
	m := eeRe.FindSubmatch(reply)
	if len(m) != 2 {
		return 0, false
	}
	var a, v int
	_, err := fmt.Sscanf(string(m[1]), "%04X%02X", &a, &v)
	if err != nil {
		return 0, false
	}
	return v, a == addr
}

type D4 struct {
	dev      Device
	rkey     uint16
	wkey     string
	verbose  bool
	revision byte
	credits  map[[2]byte]int
	rx       []byte
	open     bool
}

var enterD4 = []byte{0, 0, 0, 0x1b, 1, '@', 'E', 'J', 'L', ' ', '1', '2', '8', '4', '.', '4', '\n', '@', 'E', 'J', 'L', '\n', '@', 'E', 'J', 'L', '\n'}
var enterReply = []byte{0, 0, 0, 8, 1, 0, 0xc5, 0}

func newD4(dev Device, rkey uint16, wkey string, verbose bool) *D4 {
	return &D4{dev: dev, rkey: rkey, wkey: wkey, verbose: verbose, revision: 0x20, credits: map[[2]byte]int{}}
}
func (d *D4) log(f string, a ...any) {
	if d.verbose {
		fmt.Printf("[D4] "+f+"\n", a...)
	}
}
func (d *D4) creditsOf(c [2]byte) int     { return d.credits[c] }
func (d *D4) addCredits(c [2]byte, n int) { d.credits[c] = d.creditsOf(c) + n }

func indexOf(h, n []byte) int { return bytes.Index(h, n) }
func (d *D4) readRawUntil(marker []byte, tries int) []byte {
	var all []byte
	for i := 0; i < tries; i++ {
		b, _ := d.dev.Read(4096, 250*time.Millisecond)
		if len(b) == 0 {
			continue
		}
		all = append(all, b...)
		if indexOf(all, marker) >= 0 {
			break
		}
	}
	return all
}

func (d *D4) Open() error {
	if d.open {
		return nil
	}
	for i := 0; i < 4; i++ {
		b, _ := d.dev.Read(4096, 80*time.Millisecond)
		if len(b) == 0 {
			break
		}
	}
	if _, err := d.dev.Write(enterD4); err != nil {
		return err
	}
	seen := d.readRawUntil(enterReply, 10)
	d.log("enter %X", seen)
	if indexOf(seen, enterReply) < 0 && !(len(seen) >= 4 && seen[0] == 0 && seen[1] == 0 && seen[2] == 0) {
		return fmt.Errorf("D4 enter failed: %X", seen)
	}
	d.credits[[2]byte{0, 0}] = 0
	d.rx = nil
	init := d.txnInit(0x20)
	if len(init) == 0 {
		return fmt.Errorf("D4 init failed")
	}
	if init[0] == 2 && len(init) >= 2 {
		d.revision = init[1]
		d.log("peer revision %02X", d.revision)
		init = d.txnInit(d.revision)
	} else if init[0] == 0 && len(init) >= 2 {
		d.revision = init[1]
	}
	if len(init) == 0 || init[0] != 0 {
		return fmt.Errorf("D4 init result %X", init)
	}
	var args []byte
	if d.revision == 0x10 {
		args = packOpen10(2, 2)
	} else {
		args = packOpen20(2, 2)
	}
	oc := d.txn(1, args)
	d.log("open %X", oc)
	if len(oc) == 0 || oc[0] != 0 {
		return fmt.Errorf("EPSON-CTRL open failed: %X", oc)
	}
	d.credits[[2]byte{2, 2}] = 0
	if len(oc) >= 11 {
		d.credits[[2]byte{2, 2}] = int(binary.BigEndian.Uint16(oc[9:11]))
	}
	d.ensureCredits([2]byte{2, 2})
	if d.creditsOf([2]byte{2, 2}) < 1 {
		return fmt.Errorf("EPSON-CTRL has no D4 credits")
	}
	d.open = true
	return nil
}
func (d *D4) Close() {
	if d.open {
		_ = d.txn(2, []byte{2, 2})
		_ = d.txn(8, nil)
		d.open = false
	}
}
func packOpen20(p, s byte) []byte {
	b := make([]byte, 8)
	b[0] = p
	b[1] = s
	binary.BigEndian.PutUint16(b[2:4], 0x100)
	binary.BigEndian.PutUint16(b[4:6], 0x100)
	return b
}
func packOpen10(p, s byte) []byte {
	b := make([]byte, 10)
	b[0] = p
	b[1] = s
	binary.BigEndian.PutUint16(b[2:4], 0x100)
	binary.BigEndian.PutUint16(b[4:6], 0x100)
	return b
}
func (d *D4) txnInit(rev byte) []byte {
	d.sendPacket([2]byte{0, 0}, []byte{0, rev}, false)
	return d.pump(0x80, 12)
}
func (d *D4) txn(code byte, args []byte) []byte {
	payload := append([]byte{code}, args...)
	if code != 0 && code != 4 && d.creditsOf([2]byte{0, 0}) < 1 {
		d.sendPacket([2]byte{0, 0}, []byte{4, 0, 0, 0, 0}, false)
		d.pump(0x84, 6)
	}
	d.sendPacket([2]byte{0, 0}, payload, code != 0 && code != 4)
	return d.pump(code|0x80, 12)
}
func (d *D4) handleTx(p []byte) {
	if len(p) >= 6 && p[0] == 0x84 && p[1] == 0 {
		d.addCredits([2]byte{p[2], p[3]}, int(binary.BigEndian.Uint16(p[4:6])))
	}
}
func (d *D4) pump(want byte, tries int) []byte {
	for i := 0; i < tries; i++ {
		p, ok := d.receivePacket()
		if !ok {
			continue
		}
		d.addCredits([2]byte{p.psid, p.ssid}, p.credit)
		if p.psid == 0 && p.ssid == 0 && len(p.data) > 0 {
			d.handleTx(p.data)
			if p.data[0] == want {
				return p.data[1:]
			}
		}
	}
	return nil
}
func (d *D4) ensureCredits(cid [2]byte) {
	for i := 0; i < 6 && d.creditsOf(cid) < 1; i++ {
		if d.creditsOf([2]byte{0, 0}) < 1 {
			var q []byte
			if d.revision == 0x10 {
				q = []byte{4, 0, 0, 0, 0x80, 0xff, 0xff}
			} else {
				q = []byte{4, 0, 0, 0, 0}
			}
			d.sendPacket([2]byte{0, 0}, q, false)
			d.pump(0x84, 8)
		}
		var q []byte
		if d.revision == 0x10 {
			q = []byte{4, cid[0], cid[1], 0, 0x80, 0xff, 0xff}
		} else {
			q = []byte{4, cid[0], cid[1], 0, 0}
		}
		use := d.creditsOf([2]byte{0, 0}) >= 1
		d.sendPacket([2]byte{0, 0}, q, use)
		d.pump(0x84, 10)
	}
}
func (d *D4) sendPacket(cid [2]byte, payload []byte, check bool) {
	if check {
		c := d.creditsOf(cid)
		if c < 1 {
			return
		}
		d.credits[cid] = c - 1
	}
	p := make([]byte, 6+len(payload))
	p[0] = cid[0]
	p[1] = cid[1]
	binary.BigEndian.PutUint16(p[2:4], uint16(len(p)))
	p[4] = 1
	p[5] = 0
	copy(p[6:], payload)
	_, _ = d.dev.Write(p)
}

type d4pkt struct {
	psid, ssid byte
	credit     int
	data       []byte
}

func (d *D4) receivePacket() (d4pkt, bool) {
	for attempt := 0; attempt < 10; attempt++ {
		if len(d.rx) < 6 {
			b, _ := d.dev.Read(4096, 250*time.Millisecond)
			if len(b) == 0 {
				continue
			}
			d.rx = append(d.rx, b...)
		}
		if len(d.rx) < 6 {
			continue
		}
		ln := int(binary.BigEndian.Uint16(d.rx[2:4]))
		if ln < 6 || ln > 0x800 {
			d.rx = d.rx[1:]
			continue
		}
		for len(d.rx) < ln {
			b, _ := d.dev.Read(4096, 250*time.Millisecond)
			if len(b) == 0 {
				break
			}
			d.rx = append(d.rx, b...)
		}
		if len(d.rx) < ln {
			continue
		}
		p := d4pkt{psid: d.rx[0], ssid: d.rx[1], credit: int(d.rx[4]), data: append([]byte(nil), d.rx[6:ln]...)}
		d.rx = d.rx[ln:]
		return p, true
	}
	return d4pkt{}, false
}
func (d *D4) ctrl(payload []byte) ([]byte, error) {
	d.ensureCredits([2]byte{2, 2})
	if d.creditsOf([2]byte{2, 2}) < 1 {
		return nil, fmt.Errorf("no CTRL credit")
	}
	d.sendPacket([2]byte{2, 2}, payload, true)
	var all []byte
	for i := 0; i < 14; i++ {
		p, ok := d.receivePacket()
		if !ok {
			if len(all) > 0 {
				break
			}
			continue
		}
		d.addCredits([2]byte{p.psid, p.ssid}, p.credit)
		if p.psid == 0 && p.ssid == 0 {
			d.handleTx(p.data)
			continue
		}
		if p.psid == 2 && p.ssid == 2 && len(p.data) > 0 {
			all = append(all, p.data...)
			if bytes.IndexByte(p.data, ';') >= 0 {
				break
			}
		}
	}
	return all, nil
}
func (d *D4) ReadEEPROM(addr int) (int, error) {
	if err := d.Open(); err != nil {
		return 0, err
	}
	r, err := d.ctrl(encodeRead(d.rkey, addr))
	if err != nil {
		return 0, err
	}
	v, ok := parseEE(r, addr)
	if !ok {
		return 0, fmt.Errorf("no EE reply for 0x%04X: %q", addr, string(r))
	}
	return v, nil
}
func (d *D4) WriteEEPROM(addr, value int) error {
	if err := d.Open(); err != nil {
		return err
	}
	r, err := d.ctrl(encodeWrite(d.rkey, d.wkey, addr, value))
	if err != nil {
		return err
	}
	if !strings.Contains(string(r), ":OK;") {
		return fmt.Errorf("write rejected at 0x%04X: %q", addr, string(r))
	}
	v, err := d.ReadEEPROM(addr)
	if err != nil {
		return err
	}
	if v != value {
		return fmt.Errorf("verify failed at 0x%04X: got %02X want %02X", addr, v, value)
	}
	return nil
}
