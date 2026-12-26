package main

import (
	"net/http"
	"net/http/httptest"
	"testing"
)

// A web page can send this API a POST, but not with the custom header.
func TestSpeedNeedsHeader(t *testing.T) {
	mux := statusMux(&live{})
	for _, tc := range []struct {
		method, ip string
		header     bool
		want       int
	}{
		{"POST", "100.64.0.2", false, http.StatusForbidden},
		{"GET", "100.64.0.2", true, http.StatusMethodNotAllowed},
		{"POST", "fd7a::1", true, http.StatusBadRequest},
		{"POST", "100.64.0.2", true, http.StatusServiceUnavailable}, // no engine yet
	} {
		r := httptest.NewRequest(tc.method, "/speed?ip="+tc.ip, nil)
		if tc.header {
			r.Header.Set(speedHeader, "test")
		}
		w := httptest.NewRecorder()
		mux.ServeHTTP(w, r)
		if w.Code != tc.want {
			t.Errorf("%s ip=%s header=%v: status %d, want %d", tc.method, tc.ip, tc.header, w.Code, tc.want)
		}
	}
}
