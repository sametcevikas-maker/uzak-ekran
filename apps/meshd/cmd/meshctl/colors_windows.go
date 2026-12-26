package main

import (
	"os"

	"golang.org/x/sys/windows"
)

// enableColors turns on ANSI escape sequences in the Windows
// console; Windows Terminal has them on already.
func enableColors() {
	h := windows.Handle(os.Stdout.Fd())
	var mode uint32
	if windows.GetConsoleMode(h, &mode) == nil {
		_ = windows.SetConsoleMode(h, mode|windows.ENABLE_VIRTUAL_TERMINAL_PROCESSING)
	}
}
