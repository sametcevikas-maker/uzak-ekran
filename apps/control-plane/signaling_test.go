package main

import "testing"

// To an agent these are the server's own word, or say who its session is with.
func TestPeersCannotSendWhatOnlyTheServerSays(t *testing.T) {
	for _, msgType := range []string{
		"update", "desktop-release", "wake", "recording-request", "allowed-users", "signal-refused", "peer-connected", "peer-disconnected",
	} {
		if !serverOnly(msgType) {
			t.Errorf("%s is relayed", msgType)
		}
	}
	for _, msgType := range []string{"offer", "answer", "ice-candidate"} {
		if serverOnly(msgType) {
			t.Errorf("%s is not relayed", msgType)
		}
	}
}
