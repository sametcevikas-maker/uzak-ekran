// Package calendar knows when a planned meeting takes place, once or again and
// again, and writes that down for the calendars of phones and computers.
package calendar

import (
	"errors"
	"iter"
	"slices"
	"time"
	_ "time/tzdata" // the zones, also where the system has none
)

// How a meeting repeats.
const (
	Daily   = "daily"
	Weekly  = "weekly"
	Monthly = "monthly"
)

const (
	defaultMinutes = 60
	minMinutes     = 5
	maxMinutes     = 24 * 60
	maxEvery       = 12
	maxSkipped     = 500
	// maxTimes ends a search that finds nothing: 27 years of a daily meeting.
	maxTimes = 10_000
	dayForm  = "2006-01-02"
)

// ErrPlan is a plan that makes no sense.
var ErrPlan = errors.New("not a plan for a meeting")

// Plan is when a meeting takes place.
type Plan struct {
	Start   time.Time `json:"start"` // of the first one
	Minutes int       `json:"minutes"`
	// Zone is where the time of day stays what it is when the clocks change:
	// an IANA name such as Europe/Istanbul.
	Zone   string `json:"zone"`
	Repeat string `json:"repeat,omitempty"` // "" for once
	Every  int    `json:"every,omitempty"`  // 2 is every other day, week or month
	Days   []int  `json:"days,omitempty"`   // of a weekly one: 1 is Monday, 7 is Sunday
	Until  string `json:"until,omitempty"`  // the last day for one, as 2027-01-31; "" for no end
	// Skipped are starts that were called off.
	Skipped []time.Time `json:"skipped,omitempty"`
	// Ended is when the host last ended one that repeats.
	Ended time.Time `json:"ended,omitzero"`
	// Version grows with every change, for calendars that have an older one.
	Version int `json:"version,omitempty"`
}

// Check returns the plan with what was left out filled in, and its start moved
// to the first day that it takes place on.
func (p Plan) Check() (Plan, error) {
	loc, err := time.LoadLocation(p.Zone)
	if err != nil || p.Zone == "Local" || p.Start.IsZero() {
		return p, ErrPlan
	}
	if p.Zone == "" {
		p.Zone = "UTC"
	}
	if p.Minutes == 0 {
		p.Minutes = defaultMinutes
	}
	if p.Minutes < minMinutes || p.Minutes > maxMinutes || p.Every < 0 || p.Every > maxEvery {
		return p, ErrPlan
	}
	p.Start = p.Start.UTC().Truncate(time.Second)
	switch p.Repeat {
	case "":
		p.Every, p.Days, p.Until = 0, nil, ""
		return p, nil
	case Daily, Monthly:
		p.Days = nil
	case Weekly:
		if len(p.Days) == 0 {
			p.Days = []int{isoDay(p.Start.In(loc))}
		}
		p.Days = slices.Compact(slices.Sorted(slices.Values(p.Days)))
		if p.Days[0] < 1 || p.Days[len(p.Days)-1] > 7 {
			return p, ErrPlan
		}
	default:
		return p, ErrPlan
	}
	p.Every = max(p.Every, 1)
	if p.Until != "" {
		if _, err := time.Parse(dayForm, p.Until); err != nil {
			return p, ErrPlan
		}
	}
	for t := range p.times() {
		p.Start = t.UTC()
		return p, nil
	}
	return p, ErrPlan // it ends before it begins
}

func (p Plan) location() *time.Location {
	if loc, err := time.LoadLocation(p.Zone); err == nil {
		return loc
	}
	return time.UTC
}

func isoDay(t time.Time) int { return (int(t.Weekday())+6)%7 + 1 }

// end is when a plan with a last day is over: the midnight after it.
func (p Plan) end() (time.Time, bool) {
	day, err := time.ParseInLocation(dayForm, p.Until, p.location())
	return day.AddDate(0, 0, 1), p.Until != "" && err == nil
}

// times goes through all starts in order, also those that were called off.
func (p Plan) times() iter.Seq[time.Time] {
	return func(yield func(time.Time) bool) {
		if p.Repeat == "" {
			yield(p.Start)
			return
		}
		loc := p.location()
		first := p.Start.In(loc)
		year, month, day := first.Date()
		hour, minute, second := first.Clock()
		on := func(months, day int) time.Time {
			return time.Date(year, month+time.Month(months), day, hour, minute, second, 0, loc)
		}
		end, ends := p.end()
		left := maxTimes
		try := func(t time.Time) bool {
			if left--; left < 0 || ends && !t.Before(end) {
				return false
			}
			return t.Before(p.Start) || yield(t)
		}
		every := max(p.Every, 1)
		for n := 0; ; n += every {
			switch p.Repeat {
			case Weekly:
				monday := day - isoDay(first) + 1
				for _, d := range p.Days {
					if !try(on(0, monday+7*n+d-1)) {
						return
					}
				}
				if len(p.Days) == 0 {
					return
				}
			case Monthly:
				// The 31st is the last day of a shorter month.
				last := time.Date(year, month+time.Month(n)+1, 0, 0, 0, 0, 0, time.UTC).Day()
				if !try(on(n, min(day, last))) {
					return
				}
			default:
				if !try(on(0, day+n)) {
					return
				}
			}
		}
	}
}

func (p Plan) length() time.Duration { return time.Duration(p.Minutes) * time.Minute }

func (p Plan) skipped(t time.Time) bool { return slices.ContainsFunc(p.Skipped, t.Equal) }

// Between returns the starts of those that take place, in part at least,
// between from and to.
func (p Plan) Between(from, to time.Time) []time.Time {
	var out []time.Time
	for t := range p.times() {
		if !t.Before(to) {
			break
		}
		if t.Add(p.length()).After(from) && !p.skipped(t) {
			out = append(out, t.UTC())
		}
	}
	return out
}

// At returns the start of the one that is on at a time or comes next, and
// true; when all are over, of the last one, and false.
func (p Plan) At(now time.Time) (time.Time, bool) {
	last := p.Start
	for t := range p.times() {
		if p.skipped(t) {
			continue
		}
		last = t.UTC()
		if t.Add(p.length()).After(now) && t.After(p.Ended) {
			return last, true
		}
	}
	return last, false
}

// Skip calls one off, or puts it back.
func (p Plan) Skip(at time.Time, skip bool) (Plan, error) {
	at = at.UTC()
	found := false
	for t := range p.times() {
		if found = t.Equal(at); found || t.After(at) {
			break
		}
	}
	if !found || p.Repeat == "" {
		return p, ErrPlan
	}
	p.Skipped = slices.DeleteFunc(slices.Clone(p.Skipped), at.Equal)
	if skip {
		if len(p.Skipped) >= maxSkipped {
			return p, ErrPlan
		}
		p.Skipped = append(p.Skipped, at)
	}
	p.Version++
	return p, nil
}

// Same tells whether another plan takes place at the same times.
func (p Plan) Same(o Plan) bool {
	return p.Start.Equal(o.Start) && p.Zone == o.Zone && p.Repeat == o.Repeat && p.Every == o.Every &&
		slices.Equal(p.Days, o.Days)
}
