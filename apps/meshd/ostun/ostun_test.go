package ostun

import (
	"net/netip"
	"slices"
	"testing"
)

func pfx(ss ...string) []netip.Prefix {
	var out []netip.Prefix
	for _, s := range ss {
		out = append(out, netip.MustParsePrefix(s))
	}
	return out
}

func TestHelpers(t *testing.T) {
	got := hostPrefixes(pfx("fd7a:7a6b:6d73::6440:1/48", "100.64.0.1/10", "100.64.0.1/32"))
	if want := pfx("100.64.0.1/32", "fd7a:7a6b:6d73::6440:1/128"); !slices.Equal(got, want) {
		t.Fatalf("hostPrefixes: %v, want %v", got, want)
	}
	if got := normalize(pfx("100.64.0.3/32", "10.1.2.3/8", "100.64.0.3/32")); !slices.Equal(got, pfx("10.0.0.0/8", "100.64.0.3/32")) {
		t.Fatalf("normalize: %v", got)
	}
	add, del := diff(pfx("100.64.0.2/32", "100.64.0.3/32"), pfx("100.64.0.3/32", "100.64.0.4/32"))
	if !slices.Equal(add, pfx("100.64.0.4/32")) || !slices.Equal(del, pfx("100.64.0.2/32")) {
		t.Fatalf("diff: add %v del %v", add, del)
	}
	if got := only4(pfx("100.64.0.2/32", "fd7a::1/128")); !slices.Equal(got, pfx("100.64.0.2/32")) {
		t.Fatalf("only4: %v", got)
	}
	if got := without(pfx("100.64.0.2/32", "100.64.0.3/32"), pfx("100.64.0.3/32")); !slices.Equal(got, pfx("100.64.0.2/32")) {
		t.Fatalf("without: %v", got)
	}
}
