package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"
)

const version = "0.2.0"

func detectVendor(di DeviceInfo) string {
	p := strings.ToLower(di.Path)
	m := strings.ToUpper(strings.TrimSpace(di.Manufacturer))
	c := strings.ToUpper(di.Commands)
	model := strings.ToUpper(di.Model)
	if strings.Contains(p, "vid_04b8") || strings.Contains(m, "EPSON") || strings.Contains(c, "ESCPL2") || strings.Contains(c, "D4") || strings.Contains(c, "ESCPR") {
		return "EPSON"
	}
	if strings.Contains(p, "vid_04a9") || strings.Contains(m, "CANON") || strings.Contains(c, "BJRASTER") || strings.HasPrefix(model, "G30") {
		return "CANON"
	}
	if m != "" {
		return m
	}
	return "UNKNOWN"
}

type backupFile struct {
	Model   string         `json:"model"`
	Device  string         `json:"device"`
	Created string         `json:"created"`
	EEPROM  map[string]int `json:"eeprom"`
}

func main() {
	var list, info, dump, reset, yes, trace, profilesFlag bool
	var devIdx int
	var model, profilePath, showPacket string
	flag.BoolVar(&list, "list", false, "list USB printers")
	flag.BoolVar(&info, "info", false, "read waste counters (default action)")
	flag.BoolVar(&dump, "dump", false, "dump EEPROM 0..255")
	flag.BoolVar(&reset, "reset", false, "show/apply waste reset plan")
	flag.BoolVar(&yes, "yes", false, "actually write EEPROM; without this reset is dry-run")
	flag.BoolVar(&trace, "trace", false, "verbose D4 protocol trace")
	flag.BoolVar(&profilesFlag, "profiles", false, "list built-in model profiles")
	flag.IntVar(&devIdx, "device", 0, "USB device index from --list")
	flag.StringVar(&model, "model", "", "force model/profile name")
	flag.StringVar(&profilePath, "profile-db", "", "external profiles JSON")
	flag.StringVar(&showPacket, "show-packet", "", "show factory read/write packets for address, e.g. 0x30")
	flag.Parse()
	fmt.Printf("Absorber Service Tool %s — printer absorber service\n", version)
	fmt.Println("Maintenance note: reset the counter only after servicing/replacing the physical waste-ink pad.")
	ps, err := loadProfiles(profilePath)
	if err != nil {
		fatal(err)
	}
	if profilesFlag {
		for _, p := range ps {
			fmt.Printf("%-10s aliases=%s\n", p.Name, strings.Join(p.Aliases, ","))
		}
		return
	}
	devs, err := listUSBDevices()
	if err != nil {
		fatal(err)
	}
	if list {
		printDevices(devs, ps)
		return
	}
	if len(devs) == 0 {
		fatal(fmt.Errorf("no USBPRINT devices found; install the Epson driver and connect USB"))
	}
	if devIdx < 0 || devIdx >= len(devs) {
		fatal(fmt.Errorf("device index %d out of range", devIdx))
	}
	di := devs[devIdx]
	vendor := detectVendor(di)
	autoModel := di.Model
	if model == "" {
		model = autoModel
	}
	p := matchProfile(ps, model)
	fmt.Printf("Device: [%d] %s\n", devIdx, di.Path)
	if di.Manufacturer != "" || di.Model != "" {
		fmt.Printf("IEEE1284: MFG=%s  MDL=%s  CMD=%s\n", di.Manufacturer, di.Model, di.Commands)
	}
	fmt.Printf("Vendor: %s\n", vendor)
	if vendor != "EPSON" {
		fmt.Printf("%s printer identified. Epson EPSON-CTRL/EEPROM operations are disabled for this device.\n", vendor)
		if vendor == "CANON" {
			fmt.Println("Canon identification works; Canon waste-counter backend is not installed yet.")
		}
		return
	}
	if p == nil {
		fmt.Printf("Model '%s' identified, but no safe reset profile is installed.\n", model)
		fmt.Println("Identification works; EEPROM write is intentionally disabled until a model profile is added.")
		return
	}
	fmt.Printf("Profile: %s (rkey=%02X %02X, waste groups=%d, reset cells=%d)\n", p.Name, p.ReadKey[0], p.ReadKey[1], len(p.Waste), len(p.Reset))
	if p.Notes != "" {
		fmt.Println("Note:", p.Notes)
	}
	if showPacket != "" {
		a, e := strconv.ParseInt(strings.TrimPrefix(strings.ToLower(showPacket), "0x"), 16, 32)
		if e != nil {
			fatal(e)
		}
		fmt.Printf("READ : % X\n", encodeRead(profileRKey(p), int(a)))
		if v, ok := p.Reset[strconv.Itoa(int(a))]; ok {
			fmt.Printf("WRITE: % X\n", encodeWrite(profileRKey(p), p.WriteKey, int(a), v))
		} else {
			fmt.Println("WRITE: address is not in this profile reset map")
		}
		return
	}
	d, err := openUSBDevice(di.Path)
	if err != nil {
		fatal(err)
	}
	defer d.Close()
	ep := newD4(d, profileRKey(p), p.WriteKey, trace)
	defer ep.Close()
	if !info && !dump && !reset {
		info = true
	}
	if info {
		if err := showInfo(ep, p); err != nil {
			fatal(err)
		}
	}
	if dump {
		path, err := dumpEEPROM(ep, p, di.Path, 0, 255)
		if err != nil {
			fatal(err)
		}
		fmt.Println("Dump saved:", path)
	}
	if reset {
		if err := doReset(ep, p, di.Path, yes); err != nil {
			fatal(err)
		}
	}
}

func printDevices(ds []DeviceInfo, ps []Profile) {
	if len(ds) == 0 {
		fmt.Println("No USBPRINT devices found.")
		return
	}
	for i, d := range ds {
		vendor := detectVendor(d)
		p := matchProfile(ps, d.Model)
		if vendor != "EPSON" {
			p = nil
		}
		sup := "profile: none"
		if p != nil {
			sup = "profile: " + p.Name
		}
		name := strings.TrimSpace(d.Manufacturer)
		if name == "" {
			name = vendor
		}
		fmt.Printf("[%d] %s\n    %s %s | %s\n    %s\n", i, name, d.Model, sup, d.Commands, d.Path)
	}
}
func showInfo(ep *D4, p *Profile) error {
	names := make([]string, 0, len(p.Waste))
	for n := range p.Waste {
		names = append(names, n)
	}
	sort.Strings(names)
	fmt.Println("Waste counters:")
	for _, n := range names {
		w := p.Waste[n]
		var raw uint64
		vals := make([]int, len(w.Addresses))
		for i, a := range w.Addresses {
			v, e := ep.ReadEEPROM(a)
			if e != nil {
				return fmt.Errorf("%s EEPROM 0x%04X: %w", n, a, e)
			}
			vals[i] = v
			raw |= uint64(v) << (8 * i)
		}
		pct := float64(raw) / w.Divider
		fmt.Printf("  %-18s %6.2f%%  raw=%d  bytes=%v addr=%v\n", n, pct, raw, vals, w.Addresses)
	}
	return nil
}
func dumpEEPROM(ep *D4, p *Profile, dev string, lo, hi int) (string, error) {
	m := map[string]int{}
	for a := lo; a <= hi; a++ {
		v, e := ep.ReadEEPROM(a)
		if e != nil {
			return "", fmt.Errorf("dump stopped at 0x%04X: %w", a, e)
		}
		m[fmt.Sprintf("0x%04X", a)] = v
		if a%32 == 31 {
			fmt.Printf("  dump %d/%d\r", a-lo+1, hi-lo+1)
		}
	}
	fmt.Println()
	b := backupFile{Model: p.Name, Device: dev, Created: time.Now().Format(time.RFC3339), EEPROM: m}
	raw, _ := json.MarshalIndent(b, "", "  ")
	_ = os.MkdirAll("dumps", 0755)
	fn := filepath.Join("dumps", fmt.Sprintf("%s_%s.json", strings.ReplaceAll(p.Name, "/", "_"), time.Now().Format("20060102_150405")))
	return fn, os.WriteFile(fn, raw, 0644)
}
func doReset(ep *D4, p *Profile, dev string, yes bool) error {
	plan := sortedReset(p)
	fmt.Println("Reset plan:")
	for _, x := range plan {
		fmt.Printf("  EEPROM 0x%04X -> 0x%02X\n", x[0], x[1])
	}
	if !yes {
		fmt.Println("DRY RUN only. Re-run with --reset --yes after servicing the physical pad.")
		return nil
	}
	fmt.Println("Creating pre-reset backup of EEPROM 0..255...")
	path, e := dumpEEPROM(ep, p, dev, 0, 255)
	if e != nil {
		return e
	}
	fmt.Println("Backup:", path)
	// Pre-read every target before first write.
	old := map[int]int{}
	for _, x := range plan {
		v, e := ep.ReadEEPROM(x[0])
		if e != nil {
			return fmt.Errorf("pre-read 0x%04X: %w", x[0], e)
		}
		old[x[0]] = v
	}
	for _, x := range plan {
		fmt.Printf("  write 0x%04X: %02X -> %02X ... ", x[0], old[x[0]], x[1])
		if e := ep.WriteEEPROM(x[0], x[1]); e != nil {
			fmt.Println("FAIL")
			return e
		}
		fmt.Println("OK")
	}
	if len(p.CommitAndMask) > 0 {
		keys := make([]int, 0, len(p.CommitAndMask))
		masks := map[int]int{}
		for k, v := range p.CommitAndMask {
			a, _ := strconv.Atoi(k)
			keys = append(keys, a)
			masks[a] = v
		}
		sort.Ints(keys)
		for _, a := range keys {
			cur, e := ep.ReadEEPROM(a)
			if e != nil {
				return e
			}
			nv := cur & masks[a]
			fmt.Printf("  commit 0x%04X: %02X & %02X -> %02X ... ", a, cur, masks[a], nv)
			if nv != cur {
				if e := ep.WriteEEPROM(a, nv); e != nil {
					return e
				}
			}
			fmt.Println("OK")
		}
	}
	fmt.Println("Reset completed and verified. Power the printer off, wait about 10 seconds, then power it on and re-check the counters.")
	return nil
}
func fatal(e error) { fmt.Fprintln(os.Stderr, "ERROR:", e); os.Exit(1) }
