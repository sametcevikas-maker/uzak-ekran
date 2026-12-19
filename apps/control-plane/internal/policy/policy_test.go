package policy

import (
	"errors"
	"strings"
	"testing"

	"go.uber.org/zap"

	"uzek.local/control-plane/internal/config"
)

type fakeSettings struct {
	values  map[string]string
	failSet bool
}

func (f *fakeSettings) GetSetting(key string) (string, bool, error) {
	v, ok := f.values[key]
	return v, ok, nil
}

func (f *fakeSettings) SetSetting(key, value string) error {
	if f.failSet {
		return errors.New("disk full")
	}
	if f.values == nil {
		f.values = map[string]string{}
	}
	f.values[key] = value
	return nil
}

func newEngine(s SettingsStore) *Engine {
	e := NewEngine(config.PolicyConfig{DefaultACL: []config.ACLRule{{Action: "accept", Src: []string{"*"}, Dst: []string{"*:*"}}}}, zap.NewNop().Sugar())
	e.SetSettings(s)
	return e
}

func rule(src string) []config.ACLRule {
	return []config.ACLRule{{Action: "accept", Src: []string{src}, Dst: []string{"*:*"}}}
}

func TestUpdatePolicyIsSavedAndLoaded(t *testing.T) {
	s := &fakeSettings{}
	e := newEngine(s)
	if saved, err := e.LoadSaved(); saved || err != nil {
		t.Fatalf("nothing saved yet: %v %v", saved, err)
	}
	if err := e.UpdatePolicy(&Policy{Rules: rule("tag:a"), ExitNodes: []string{"pc-1"}}); err != nil {
		t.Fatal(err)
	}

	e2 := newEngine(s) // a restart: config.yaml's policy first, then the saved one
	if got := e2.Rules(); got[0].Src[0] != "*" {
		t.Fatalf("before LoadSaved: %+v", got)
	}
	saved, err := e2.LoadSaved()
	if err != nil || !saved {
		t.Fatalf("LoadSaved = %v %v", saved, err)
	}
	if got := e2.GetPolicy(); got.Rules[0].Src[0] != "tag:a" || len(got.ExitNodes) != 1 {
		t.Fatalf("after LoadSaved: %+v", got)
	}
}

func TestFailedSaveDoesNotApplyThePolicy(t *testing.T) {
	s := &fakeSettings{failSet: true}
	e := newEngine(s)
	called := false
	e.SetOnChange(func() { called = true })
	err := e.UpdatePolicy(&Policy{Rules: rule("tag:a")})
	if err == nil || !strings.Contains(err.Error(), "saving policy") {
		t.Fatalf("UpdatePolicy error = %v", err)
	}
	if got := e.Rules(); got[0].Src[0] != "*" || called {
		t.Fatalf("a policy that was not saved was applied: %+v (onChange %v)", got, called)
	}
}

func TestSavedPolicyThatFailsValidationIsNotUsed(t *testing.T) {
	s := &fakeSettings{values: map[string]string{SettingsKey: `{"rules":[{"Action":"accept","Src":["bad"],"Dst":["*:*"]}]}`}}
	e := newEngine(s)
	e.SetValidator(func([]config.ACLRule) error { return errors.New("bad rule") })
	saved, err := e.LoadSaved()
	if saved || err == nil {
		t.Fatalf("LoadSaved = %v %v, want an error", saved, err)
	}
	if got := e.Rules(); got[0].Src[0] != "*" {
		t.Fatalf("the configured policy must stay: %+v", got)
	}

	s.values[SettingsKey] = "{not json"
	if saved, err := e.LoadSaved(); saved || err == nil {
		t.Fatalf("garbage: %v %v", saved, err)
	}
}

func TestWithoutSettingsPolicyStaysInMemory(t *testing.T) {
	e := NewEngine(config.PolicyConfig{}, zap.NewNop().Sugar())
	if err := e.UpdatePolicy(&Policy{Rules: rule("tag:a")}); err != nil {
		t.Fatal(err)
	}
	if saved, err := e.LoadSaved(); saved || err != nil {
		t.Fatalf("LoadSaved without settings: %v %v", saved, err)
	}
}
