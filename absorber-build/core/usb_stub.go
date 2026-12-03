//go:build !windows

package main

import "fmt"

func listUSBDevices() ([]DeviceInfo, error) {
	return nil, fmt.Errorf("USBPRINT enumeration is available only on Windows")
}
func openUSBDevice(path string) (Device, error) {
	return nil, fmt.Errorf("USBPRINT is available only on Windows")
}
