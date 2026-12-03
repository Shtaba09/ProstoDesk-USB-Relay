//go:build windows

package main

import (
	"fmt"
	"runtime"
	"sync"
	"syscall"
	"time"
	"unsafe"
)

type guid struct {
	Data1          uint32
	Data2, uint16x uint16
	Data3          uint16
	Data4          [8]byte
}

// Keep explicit names to preserve Windows GUID layout.
type winGUID struct {
	Data1 uint32
	Data2 uint16
	Data3 uint16
	Data4 [8]byte
}
type spDeviceInterfaceData struct {
	CbSize             uint32
	InterfaceClassGuid winGUID
	Flags              uint32
	Reserved           uintptr
}

var usbPrintGUID = winGUID{0x28D78FAD, 0x5A12, 0x11D1, [8]byte{0xAE, 0x5B, 0, 0, 0xF8, 0x03, 0xA8, 0xC2}}

var (
	setupapi  = syscall.NewLazyDLL("setupapi.dll")
	kernel32  = syscall.NewLazyDLL("kernel32.dll")
	pGetClass = setupapi.NewProc("SetupDiGetClassDevsW")
	pEnum     = setupapi.NewProc("SetupDiEnumDeviceInterfaces")
	pDetail   = setupapi.NewProc("SetupDiGetDeviceInterfaceDetailW")
	pDestroy  = setupapi.NewProc("SetupDiDestroyDeviceInfoList")
	pCreate   = kernel32.NewProc("CreateFileW")
	pWrite    = kernel32.NewProc("WriteFile")
	pRead     = kernel32.NewProc("ReadFile")
	pCancel   = kernel32.NewProc("CancelIoEx")
	pIoctl    = kernel32.NewProc("DeviceIoControl")
	pClose    = kernel32.NewProc("CloseHandle")
)

const (
	digcfPresent         = 2
	digcfDeviceInterface = 0x10
	genericRead          = 0x80000000
	genericWrite         = 0x40000000
	shareRead            = 1
	shareWrite           = 2
	openExisting         = 3
	ioctl1284            = 0x00220034
)

var invalidHandle = ^uintptr(0)

func listPaths() ([]string, error) {
	g := usbPrintGUID
	h, _, e := pGetClass.Call(uintptr(unsafe.Pointer(&g)), 0, 0, digcfPresent|digcfDeviceInterface)
	if h == invalidHandle {
		return nil, e
	}
	defer pDestroy.Call(h)
	var out []string
	for idx := uint32(0); ; idx++ {
		d := spDeviceInterfaceData{CbSize: uint32(unsafe.Sizeof(spDeviceInterfaceData{}))}
		r, _, _ := pEnum.Call(h, 0, uintptr(unsafe.Pointer(&g)), uintptr(idx), uintptr(unsafe.Pointer(&d)))
		if r == 0 {
			break
		}
		var need uint32
		pDetail.Call(h, uintptr(unsafe.Pointer(&d)), 0, 0, uintptr(unsafe.Pointer(&need)), 0)
		if need < 8 {
			continue
		}
		buf := make([]byte, need)
		cb := uint32(6)
		if unsafe.Sizeof(uintptr(0)) == 8 {
			cb = 8
		}
		*(*uint32)(unsafe.Pointer(&buf[0])) = cb
		r, _, _ = pDetail.Call(h, uintptr(unsafe.Pointer(&d)), uintptr(unsafe.Pointer(&buf[0])), uintptr(need), uintptr(unsafe.Pointer(&need)), 0)
		if r == 0 {
			continue
		}
		u := (*[1 << 20]uint16)(unsafe.Pointer(&buf[4]))[: (len(buf)-4)/2 : (len(buf)-4)/2]
		out = append(out, syscall.UTF16ToString(u))
		runtime.KeepAlive(buf)
	}
	return out, nil
}

type winDevice struct {
	h    uintptr
	path string
	mu   sync.Mutex
}

func openUSBDevice(path string) (Device, error) {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return nil, err
	}
	h, _, e := pCreate.Call(uintptr(unsafe.Pointer(p)), genericRead|genericWrite, shareRead|shareWrite, 0, openExisting, 0, 0)
	if h == invalidHandle {
		return nil, fmt.Errorf("CreateFileW: %v", e)
	}
	return &winDevice{h: h, path: path}, nil
}
func (d *winDevice) Path() string { return d.path }
func (d *winDevice) Close() error {
	if d.h != 0 && d.h != invalidHandle {
		pCancel.Call(d.h, 0)
		pClose.Call(d.h)
		d.h = invalidHandle
	}
	return nil
}
func (d *winDevice) Write(b []byte) (int, error) {
	d.mu.Lock()
	defer d.mu.Unlock()
	if len(b) == 0 {
		return 0, nil
	}
	var n uint32
	r, _, e := pWrite.Call(d.h, uintptr(unsafe.Pointer(&b[0])), uintptr(len(b)), uintptr(unsafe.Pointer(&n)), 0)
	runtime.KeepAlive(b)
	if r == 0 {
		return int(n), fmt.Errorf("WriteFile: %v", e)
	}
	return int(n), nil
}

type rr struct {
	b   []byte
	err error
}

func (d *winDevice) Read(size int, to time.Duration) ([]byte, error) {
	ch := make(chan rr, 1)
	go func() {
		d.mu.Lock()
		defer d.mu.Unlock()
		buf := make([]byte, size)
		var n uint32
		r, _, e := pRead.Call(d.h, uintptr(unsafe.Pointer(&buf[0])), uintptr(size), uintptr(unsafe.Pointer(&n)), 0)
		runtime.KeepAlive(buf)
		if r == 0 {
			errno, _ := e.(syscall.Errno)
			if errno == 995 || errno == 0 {
				ch <- rr{[]byte{}, nil}
				return
			}
			ch <- rr{nil, fmt.Errorf("ReadFile: %v", e)}
			return
		}
		ch <- rr{append([]byte(nil), buf[:n]...), nil}
	}()
	select {
	case x := <-ch:
		return x.b, x.err
	case <-time.After(to):
		pCancel.Call(d.h, 0)
		select {
		case x := <-ch:
			return x.b, x.err
		case <-time.After(500 * time.Millisecond):
			return []byte{}, nil
		}
	}
}
func (d *winDevice) ID1284() (string, error) {
	buf := make([]byte, 2048)
	var n uint32
	r, _, e := pIoctl.Call(d.h, ioctl1284, 0, 0, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)), uintptr(unsafe.Pointer(&n)), 0)
	runtime.KeepAlive(buf)
	if r == 0 {
		return "", fmt.Errorf("DeviceIoControl: %v", e)
	}
	start := 0
	if n >= 2 && buf[0] == 0xcb && buf[1] == 0xcb {
		start = 2
	}
	return string(buf[start:n]), nil
}
func listUSBDevices() ([]DeviceInfo, error) {
	paths, err := listPaths()
	if err != nil {
		return nil, err
	}
	out := make([]DeviceInfo, 0, len(paths))
	for _, p := range paths {
		d, err := openUSBDevice(p)
		if err != nil {
			out = append(out, DeviceInfo{Path: p, Model: "(open failed: " + err.Error() + ")"})
			continue
		}
		id, _ := d.ID1284()
		d.Close()
		x := parse1284(id)
		x.Path = p
		out = append(out, x)
	}
	return out, nil
}
