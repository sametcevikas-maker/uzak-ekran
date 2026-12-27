package calendar

import (
	"fmt"
	"io"
	"slices"
	"strings"
	"time"
	"unicode/utf8"
)

// Event is a meeting for a calendar (RFC 5545).
type Event struct {
	ID    string
	Title string
	Host  string
	Link  string // where to join; may be ""
	Plan  Plan
	// Changed is when it was made or last changed.
	Changed time.Time
}

const (
	utcForm   = "20060102T150405Z"
	localForm = "20060102T150405"
	// zoneYears is how far ahead changes of the clocks are written down.
	zoneYears = 10
)

var dayNames = [...]string{"MO", "TU", "WE", "TH", "FR", "SA", "SU"}

// Write writes a calendar with these events.
func Write(w io.Writer, name string, events []Event, now time.Time) error {
	b := &strings.Builder{}
	line(b, "BEGIN:VCALENDAR")
	line(b, "VERSION:2.0")
	line(b, "PRODID:-//Uzak Ekran//Toplantilar//TR")
	line(b, "CALSCALE:GREGORIAN")
	line(b, "METHOD:PUBLISH")
	line(b, "X-WR-CALNAME:"+text(name))
	line(b, "REFRESH-INTERVAL;VALUE=DURATION:PT1H")
	line(b, "X-PUBLISHED-TTL:PT1H")
	zones := map[string]time.Time{} // with the earliest start in each
	for _, e := range events {
		if since, known := zones[e.Plan.Zone]; e.Plan.Repeat != "" && (!known || e.Plan.Start.Before(since)) {
			zones[e.Plan.Zone] = e.Plan.Start
		}
	}
	for _, e := range events {
		if since, wanted := zones[e.Plan.Zone]; wanted && e.Plan.Repeat != "" {
			zone(b, e.Plan.Zone, e.Plan.location(), since, now.AddDate(zoneYears, 0, 0))
			delete(zones, e.Plan.Zone)
		}
	}
	for _, e := range events {
		event(b, e)
	}
	line(b, "END:VCALENDAR")
	_, err := io.WriteString(w, b.String())
	return err
}

func event(b *strings.Builder, e Event) {
	p := e.Plan
	line(b, "BEGIN:VEVENT")
	line(b, "UID:"+e.ID+"@uzak-ekran")
	line(b, "DTSTAMP:"+e.Changed.UTC().Format(utcForm))
	line(b, fmt.Sprintf("SEQUENCE:%d", p.Version))
	if p.Repeat == "" {
		line(b, "DTSTART:"+p.Start.UTC().Format(utcForm))
	} else {
		loc := p.location()
		line(b, "DTSTART;TZID="+p.Zone+":"+p.Start.In(loc).Format(localForm))
		line(b, "RRULE:"+p.rule())
		for _, t := range slices.SortedFunc(slices.Values(p.Skipped), time.Time.Compare) {
			line(b, "EXDATE;TZID="+p.Zone+":"+t.In(loc).Format(localForm))
		}
	}
	line(b, fmt.Sprintf("DURATION:PT%dM", p.Minutes))
	line(b, "SUMMARY:"+text(e.Title))
	about := "Yöneten: " + e.Host
	if e.Link != "" {
		about += "\nKatılmak için: " + e.Link
		line(b, "LOCATION:"+text(e.Link))
		line(b, "URL:"+e.Link)
	}
	line(b, "DESCRIPTION:"+text(about))
	line(b, "BEGIN:VALARM")
	line(b, "ACTION:DISPLAY")
	line(b, "DESCRIPTION:"+text(e.Title))
	line(b, "TRIGGER:-PT10M")
	line(b, "END:VALARM")
	line(b, "END:VEVENT")
}

// rule is the plan's repetition as calendars write it.
func (p Plan) rule() string {
	parts := []string{"FREQ=" + strings.ToUpper(p.Repeat)}
	if p.Every > 1 {
		parts = append(parts, fmt.Sprintf("INTERVAL=%d", p.Every))
	}
	if end, ends := p.end(); ends {
		parts = append(parts, "UNTIL="+end.Add(-time.Second).UTC().Format(utcForm))
	}
	switch p.Repeat {
	case Weekly:
		days := make([]string, len(p.Days))
		for i, d := range p.Days {
			days[i] = dayNames[d-1]
		}
		parts = append(parts, "WKST=MO", "BYDAY="+strings.Join(days, ","))
	case Monthly:
		day := p.Start.In(p.location()).Day()
		if day <= 28 {
			parts = append(parts, fmt.Sprintf("BYMONTHDAY=%d", day))
			break
		}
		// The last of these days that the month has.
		days := []string{}
		for d := 28; d <= day; d++ {
			days = append(days, fmt.Sprint(d))
		}
		parts = append(parts, "BYMONTHDAY="+strings.Join(days, ","), "BYSETPOS=-1")
	}
	return strings.Join(parts, ";")
}

// zone writes what the clocks of a place show from one time to another.
func zone(b *strings.Builder, name string, loc *time.Location, from, to time.Time) {
	offset := func(seconds int) string {
		sign := '+'
		if seconds < 0 {
			sign, seconds = '-', -seconds
		}
		s := fmt.Sprintf("%c%02d%02d", sign, seconds/3600, seconds/60%60)
		if seconds%60 != 0 { // before clocks were set by zones
			s += fmt.Sprintf("%02d", seconds%60)
		}
		return s
	}
	line(b, "BEGIN:VTIMEZONE")
	line(b, "TZID:"+name)
	for t := from.In(loc); ; {
		start, end := t.ZoneBounds()
		label, now := t.Zone()
		before := now
		began := "19700101T000000"
		if !start.IsZero() {
			_, before = start.Add(-time.Second).Zone()
			// By the clock as it was until then.
			began = start.UTC().Add(time.Duration(before) * time.Second).Format(localForm)
		}
		kind := "STANDARD"
		if t.IsDST() {
			kind = "DAYLIGHT"
		}
		line(b, "BEGIN:"+kind)
		line(b, "DTSTART:"+began)
		line(b, "TZOFFSETFROM:"+offset(before))
		line(b, "TZOFFSETTO:"+offset(now))
		line(b, "TZNAME:"+text(label))
		line(b, "END:"+kind)
		if end.IsZero() || end.After(to) {
			break
		}
		t = end
	}
	line(b, "END:VTIMEZONE")
}

// text is a value with what has a meaning in it marked.
func text(s string) string {
	return strings.NewReplacer(`\`, `\\`, ";", `\;`, ",", `\,`, "\r\n", `\n`, "\n", `\n`, "\r", "").Replace(s)
}

// line writes one, broken where it is longer than 75 bytes.
func line(b *strings.Builder, s string) {
	const limit = 75
	room := limit
	for len(s) > room {
		cut := room
		for !utf8.RuneStart(s[cut]) {
			cut--
		}
		b.WriteString(s[:cut])
		b.WriteString("\r\n ")
		s = s[cut:]
		room = limit - 1 // the space
	}
	b.WriteString(s)
	b.WriteString("\r\n")
}
