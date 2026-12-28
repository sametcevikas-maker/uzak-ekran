package access

import (
	"net/http"
	"net/http/httptest"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/node"
	"uzek.local/control-plane/internal/quota"
	"uzek.local/control-plane/internal/sharing"
)

// signUp adds somebody who signed up, with one computer: "can" has can-1.
func (s *server) signUp(name string) {
	s.t.Helper()
	firm, err := s.Companies.SignUp(name, companies.KindPersonal, name+"@x.com")
	if err != nil {
		s.t.Fatal(err)
	}
	u, err := s.Users.Add(auth.NewAccount{
		Email: name + "@x.com", Password: "some-password", Name: name, Company: firm.ID, Access: auth.Access{Role: auth.RoleCompanyAdmin},
	})
	if err != nil {
		s.t.Fatal(err)
	}
	s.ids[name] = u.ID
	s.addComputer(name+"-1", firm.ID)
}

func (s *server) addComputer(id, company string) {
	s.t.Helper()
	if _, err := s.Nodes.RegisterSimple(id, "key-"+id, id); err != nil {
		s.t.Fatal(err)
	}
	if err := s.Nodes.Move(id, company, ""); err != nil {
		s.t.Fatal(err)
	}
}

func (s *server) companyID(name string) string {
	u, _ := s.Users.Get(s.ids[name])
	return u.Company
}

// number is the number of an account ("can") or a computer ("can-1").
func (s *server) number(of string) string {
	s.t.Helper()
	ref := sharing.Node(of)
	if id, ok := s.ids[of]; ok {
		ref = sharing.User(id)
	}
	n, err := s.Sharing.Numbers(ref)
	if err != nil {
		s.t.Fatal(err)
	}
	return n[ref]
}

func (s *server) sharing(as string) map[string]any {
	s.t.Helper()
	return s.want(as, "GET", "/sharing", "", 200, "")
}

func (s *server) ask(as, of string) string {
	s.t.Helper()
	id, _ := s.want(as, "POST", "/sharing/requests", `{"number":"`+s.number(of)+`"}`, 202, "")["id"].(string)
	return id
}

func (s *server) wantComputers(as string, want ...string) {
	s.t.Helper()
	if got := s.computers(as); !slices.Equal(got, want) {
		s.t.Errorf("%s sees %v, want %v", as, got, want)
	}
}

func TestWhoSignedUpIsOnTheirOwn(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.addComputer("can-2", s.companyID("can"))
	s.wantComputers("can", "can-1", "can-2")
	// Not even who runs the server sees their computers, or takes them.
	s.wantComputers("admin", "beta-1", "beta-2", "pc-1", "pc-2")
	s.want("admin", "GET", "/nodes/can-1", "", 404, "node_not_found")
	s.want("admin", "DELETE", "/nodes/can-1", "", 404, "node_not_found")
	s.want("admin", "PUT", "/nodes/can-1/company", `{"company":"main"}`, 404, "node_not_found")
	s.want("admin", "PUT", "/nodes/can-1/company", `{"company":"`+s.companyID("can")+`"}`, 404, "node_not_found")
	if s.MaySignal(Address(s.ids["admin"], "x"), "can-1") {
		t.Error("the server's admin can connect without permission")
	}
	if got := s.UsersOf("can-1"); !slices.Equal(got, []string{s.ids["can"]}) {
		t.Errorf("can-1 is told of %v", got)
	}
}

func TestAskAndAccept(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")

	r := s.ask("ece", "can-1")
	if again := s.ask("ece", "can-1"); again != r {
		t.Error("asking twice makes two requests")
	}
	if !slices.Contains(s.toldPeople, s.ids["can"]) {
		t.Error("nobody told can")
	}
	in := s.sharing("can")["incoming"].([]any)
	if len(in) != 1 {
		t.Fatalf("incoming: %v", in)
	}
	from := in[0].(map[string]any)["from"].(map[string]any)
	if from["email"] != "ece@x.com" || in[0].(map[string]any)["computer"] != "can-1" {
		t.Errorf("request: %v", in[0])
	}
	// The asker learns nothing from a number but that it exists.
	sent := s.sharing("ece")["sent"].([]any)[0].(map[string]any)
	if len(sent) != 4 || sent["refused"] != false || sent["number"] != s.number("can-1") {
		t.Errorf("sent: %v", sent)
	}
	s.wantComputers("ece", "ece-1")

	accept := "/sharing/requests/" + r + "/accept"
	for _, who := range []string{"ece", "admin", "boss"} {
		s.want(who, "POST", accept, `{"computers":["can-1"],"hours":1}`, 404, "not_found")
	}
	s.want("can", "POST", accept, `{"computers":["can-1"]}`, 400, "bad_hours")
	s.want("can", "POST", accept, `{"hours":1}`, 400, "no_computers")
	s.want("can", "POST", accept, `{"computers":["pc-1"],"hours":1}`, 400, "bad_computer")
	s.told = nil
	s.want("can", "POST", accept, `{"computers":["can-1"],"hours":1}`, 201, "")
	if !slices.Equal(s.told, []string{"can-1"}) {
		t.Errorf("told %v", s.told)
	}
	s.want("can", "POST", accept, `{"computers":["can-1"],"hours":1}`, 404, "not_found")

	s.wantComputers("ece", "can-1", "ece-1")
	s.wantComputers("can", "can-1") // it does not work the other way round
	if !s.MaySignal(Address(s.ids["ece"], "x"), "can-1") || !s.MaySignal("can-1", Address(s.ids["ece"], "x")) {
		t.Error("ece cannot connect")
	}
	if !slices.Contains(s.UsersOf("can-1"), s.ids["ece"]) {
		t.Error("the computer is not told of ece")
	}
	// Connecting is all it is for.
	s.want("ece", "GET", "/nodes/can-1", "", 404, "node_not_found")
	s.want("ece", "DELETE", "/nodes/can-1", "", 404, "node_not_found")
	if s.MayUse(s.ids["ece"], "can-1") {
		t.Error("the recordings and Windows Remote Desktop are not shared")
	}
	for _, n := range s.want("ece", "GET", "/nodes", "", 200, "")["nodes"].([]any) {
		n := n.(map[string]any)
		if n["id"] != "can-1" {
			if n["number"] == nil || n["shared"] != nil {
				t.Errorf("ece's own: %v", n)
			}
			continue
		}
		if n["public_key"] != "" || n["company"] != "" || n["number"] != nil || n["shared"].(map[string]any)["owner"] != "can" {
			t.Errorf("shared: %v", n)
		}
	}
	// Asking for what one has says so.
	if out := s.want("ece", "POST", "/sharing/requests", `{"number":"`+s.number("can-1")+`"}`, 200, ""); out["allowed"] != true {
		t.Errorf("%v", out)
	}

	g := s.sharing("can")["given"].([]any)[0].(map[string]any)
	if s.sharing("ece")["received"].([]any)[0].(map[string]any)["id"] != g["id"] {
		t.Error("ece does not see the permission")
	}
	s.told = nil
	s.want("admin", "DELETE", "/sharing/grants/"+g["id"].(string), "", 404, "not_found")
	s.want("can", "DELETE", "/sharing/grants/"+g["id"].(string), "", 200, "")
	s.wantComputers("ece", "ece-1")
	if !slices.Equal(s.told, []string{"can-1"}) || slices.Contains(s.UsersOf("can-1"), s.ids["ece"]) {
		t.Error("the computer does not learn that ece lost it")
	}
}

func TestRefuse(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")
	r := s.ask("ece", "can")
	s.want("can", "POST", "/sharing/requests/"+r+"/refuse", "", 200, "")
	s.want("can", "POST", "/sharing/requests/"+r+"/accept", `{"all":true,"hours":0}`, 404, "not_found")
	s.want("ece", "POST", "/sharing/requests", `{"number":"`+s.number("can")+`"}`, 409, "refused")
	s.want("ece", "DELETE", "/sharing/requests/"+r, "", 409, "refused")
	if sent := s.sharing("ece")["sent"].([]any)[0].(map[string]any); sent["refused"] != true {
		t.Errorf("%v", sent)
	}
	if in := s.sharing("can")["incoming"].([]any); len(in) != 0 {
		t.Errorf("can still sees %v", in)
	}
	// One that was not answered can be taken back.
	r = s.ask("ece", "can-1")
	s.want("can", "DELETE", "/sharing/requests/"+r, "", 404, "not_found")
	s.want("ece", "DELETE", "/sharing/requests/"+r, "", 200, "")
	if in := s.sharing("can")["incoming"].([]any); len(in) != 0 {
		t.Errorf("can still sees %v", in)
	}
}

func TestGiveToAnAccount(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")
	give := func(as, to, rest string, status int, code string) {
		t.Helper()
		s.want(as, "POST", "/sharing/grants", `{"number":"`+to+`",`+rest+`}`, status, code)
	}
	give("can", s.number("ece"), `"all":true,"hours":0`, 201, "")
	s.wantComputers("ece", "can-1", "ece-1")
	s.addComputer("can-2", s.companyID("can")) // all means those to come, too
	s.wantComputers("ece", "can-1", "can-2", "ece-1")
	if out := s.want("ece", "POST", "/sharing/requests", `{"number":"`+s.number("can")+`"}`, 200, ""); len(out["computers"].([]any)) != 2 {
		t.Errorf("%v", out)
	}
	// ece may leave.
	s.want("ece", "DELETE", "/sharing/grants/"+s.sharing("ece")["received"].([]any)[0].(map[string]any)["id"].(string), "", 200, "")
	s.wantComputers("ece", "ece-1")

	give("can", s.number("can"), `"all":true,"hours":0`, 409, "own_id")
	give("can", s.number("can-2"), `"all":true,"hours":0`, 409, "own_id")
	give("can", "100000000", `"all":true,"hours":0`, 404, "unknown_id")
	give("can", s.number("ece"), `"computers":["ece-1"],"hours":0`, 400, "bad_computer")
	give("can", s.number("ece"), `"all":true,"hours":-1`, 400, "bad_hours")
	give("worker", s.number("ece"), `"all":true,"hours":0`, 403, "not_admin")

	p := s.want("can", "POST", "/sharing/lookup", `{"number":" `+s.number("ece")[:3]+"-"+s.number("ece")[3:]+`"}`, 200, "")["party"].(map[string]any)
	if p["name"] != "ece" || p["email"] != "ec***@x.com" {
		t.Errorf("lookup: %v", p)
	}
}

func TestGiveToAComputer(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")
	s.want("can", "POST", "/sharing/grants", `{"number":"`+s.number("beta-1")+`","computers":["can-1"],"hours":24}`, 201, "")
	// Whoever may use beta-1 connects.
	s.wantComputers("boss", "beta-1", "beta-2", "can-1")
	s.wantComputers("worker", "beta-1", "can-1")
	s.wantComputers("admin", "beta-1", "beta-2", "can-1", "pc-1", "pc-2")
	s.wantComputers("ayse", "pc-1")
	// But does not pass it on: ece may connect to beta-1, not through it.
	s.want("boss", "POST", "/sharing/grants", `{"number":"`+s.number("ece")+`","computers":["beta-1"],"hours":0}`, 201, "")
	s.wantComputers("ece", "beta-1", "ece-1")
	// Who loses the computer loses what it was given.
	s.told = nil
	before, after, err := s.Users.Update(s.ids["worker"], auth.Change{Access: &auth.Access{Role: auth.RoleMember}})
	if err != nil {
		t.Fatal(err)
	}
	s.AccountChanged(before, after)
	s.wantComputers("worker")
	if !slices.Contains(s.told, "can-1") {
		t.Errorf("told %v", s.told)
	}
	// So does everybody when it is gone.
	if err := s.move("beta-1", companies.Main, ""); err != nil {
		t.Fatal(err)
	}
	s.wantComputers("boss", "beta-2")
	s.wantComputers("ece", "ece-1")
}

func TestWhoCanBeAsked(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	for of, code := range map[string]string{"worker": "cannot_grant", "ayse": "cannot_grant"} {
		s.want("can", "POST", "/sharing/requests", `{"number":"`+s.number(of)+`"}`, 409, code)
	}
	s.want("can", "POST", "/sharing/requests", `{"number":"`+s.number("can")+`"}`, 409, "own_id")
	// A guest's number leads nowhere: they have nothing to give or to use.
	s.want("can", "POST", "/sharing/requests", `{"number":"`+s.number("guest")+`"}`, 404, "unknown_id")
	s.want("can", "POST", "/sharing/lookup", `{"number":"`+s.number("guest")+`"}`, 404, "unknown_id")
	// A computer's admins answer for it, also when a colleague asks.
	r := s.ask("ayse", "pc-2")
	s.want("boss", "POST", "/sharing/requests/"+r+"/accept", `{"computers":["pc-2"],"hours":1}`, 404, "not_found")
	s.want("admin", "POST", "/sharing/requests/"+r+"/accept", `{"computers":["pc-2"],"hours":1}`, 201, "")
	s.wantComputers("ayse", "pc-1", "pc-2")
}

func TestNumbersCannotBeSearched(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	for i := 0; i < numberTries; i++ {
		s.want("can", "POST", "/sharing/lookup", `{"number":"123"}`, 404, "unknown_id")
	}
	s.want("can", "POST", "/sharing/lookup", `{"number":"`+s.number("pc-1")+`"}`, 429, "too_many_tries")
	s.want("can", "POST", "/sharing/requests", `{"number":"`+s.number("pc-1")+`"}`, 429, "too_many_tries")
}

func TestPermissionRunsOut(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")
	soon := time.Now().Add(50 * time.Millisecond)
	if _, err := s.Sharing.Give("", []sharing.Grant{{Company: s.companyID("can"), To: sharing.User(s.ids["ece"]), ExpiresAt: &soon}}); err != nil {
		t.Fatal(err)
	}
	s.wantComputers("ece", "can-1", "ece-1")
	s.told = nil
	s.ExpireShared()
	if len(s.told) != 0 {
		t.Error("ended early")
	}
	time.Sleep(60 * time.Millisecond)
	s.wantComputers("ece", "ece-1")
	s.ExpireShared()
	if !slices.Equal(s.told, []string{"can-1"}) || !slices.Contains(s.toldPeople, s.ids["ece"]) {
		t.Errorf("told %v and %v", s.told, s.toldPeople)
	}
}

func TestDeletingWhoSignedUp(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")
	firm := s.companyID("can")
	s.want("can", "POST", "/sharing/grants", `{"number":"`+s.number("ece")+`","all":true,"hours":0}`, 201, "")
	s.want("ece", "POST", "/sharing/grants", `{"number":"`+s.number("can")+`","all":true,"hours":0}`, 201, "")
	can, _ := s.Users.Get(s.ids["can"])
	if err := s.Users.Remove(can.ID); err != nil {
		t.Fatal(err)
	}
	s.told = nil
	s.AccountChanged(can, nil)
	if _, ok := s.Companies.Get(firm); ok || len(s.Nodes.InCompany(firm)) != 0 {
		t.Error("can's company or computer is still there")
	}
	if len(s.Sharing.Grants()) != 0 || !slices.Contains(s.told, "ece-1") {
		t.Errorf("permissions left: %v, told %v", s.Sharing.Grants(), s.told)
	}
	s.wantComputers("ece", "ece-1")

	// A company the server's admin made stays.
	for _, name := range []string{"boss", "worker"} {
		u, _ := s.Users.Get(s.ids[name])
		if err := s.Users.Remove(u.ID); err != nil {
			t.Fatal(err)
		}
		s.AccountChanged(u, nil)
	}
	if _, ok := s.Companies.Get(s.beta); !ok || len(s.Nodes.InCompany(s.beta)) != 2 {
		t.Error("beta was deleted with its last account")
	}
}

func TestSharingWithoutADatabase(t *testing.T) {
	s := newServer(t)
	s.Sharing = sharing.New()
	if out := s.sharing("admin"); out["available"] != false || out["number"] != "" {
		t.Errorf("%v", out)
	}
	s.want("admin", "POST", "/sharing/lookup", `{"number":"123456789"}`, http.StatusConflict, "storage_required")
	s.wantComputers("ayse", "pc-1")
	if strings.Contains(s.Number("pc-1"), "1") {
		t.Error("a number that is not saved")
	}
}

func TestLimitsAreShownToTheMember(t *testing.T) {
	s := newServer(t)
	s.Quota = &quota.Quota{
		Limits: quota.Limits{Computers: 10, Accounts: 5, Storage: 1000}, Companies: s.Companies, Users: s.Users,
		Stored: []func(string, []string) (int64, error){func(_ string, of []string) (int64, error) { return int64(len(of)) * 100, nil }},
	}
	s.signUp("can")
	own := s.want("can", "GET", "/companies", "", 200, "")["companies"].([]any)[0].(map[string]any)
	limits, _ := own["limits"].(map[string]any)
	if limits["computers"] != 10.0 || limits["accounts"] != 5.0 || limits["storage"] != 1000.0 || own["storage"] != 100.0 || own["computers"] != 1.0 {
		t.Errorf("can's company: %v", own)
	}
	for _, c := range s.want("admin", "GET", "/companies", "", 200, "")["companies"].([]any) {
		if c := c.(map[string]any); c["limits"] != nil || c["storage"] != nil {
			t.Errorf("shown to who runs the server: %v", c)
		}
	}
}

// What somebody leaves behind who signed up does not fall to who runs the server.
func TestAClosedCompanyIsNobodyElses(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	firm := s.companyID("can")
	can, _ := s.Users.Get(s.ids["can"])
	if err := s.Users.Remove(can.ID); err != nil {
		t.Fatal(err)
	}
	closed := ""
	s.Closed = func(company string) { closed = company }
	s.AccountChanged(can, nil)
	if !s.Nodes.Blocked("key-can-1") || closed != firm {
		t.Fatalf("can's computer is not blocked, or the company not closed: %q", closed)
	}
	c, _ := gin.CreateTestContext(httptest.NewRecorder())
	c.Set(auth.CtxUserID, s.ids["admin"])
	if s.Caller(c).Manages(firm) {
		t.Error("the server's admin manages what is left of can's company")
	}
	if !s.Caller(c).Manages(s.beta) {
		t.Error("the server's admin does not manage beta")
	}
	// Even if a computer of it came back, it would be out of reach.
	if err := s.Nodes.Unblock(node.BlockID("key-can-1"), ""); err != nil {
		t.Fatal(err)
	}
	if s.MayUse(s.ids["admin"], "can-1") {
		t.Error("the server's admin uses can's computer")
	}
}

func TestAnAccountForMeetingsOnlyLosesWhatWasShared(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.want("can", "POST", "/sharing/grants", `{"number":"`+s.number("ayse")+`","all":true,"hours":0}`, 201, "")
	s.told = nil
	before, after, err := s.Users.Update(s.ids["ayse"], auth.Change{Access: &auth.Access{Role: auth.RoleMeeting}})
	if err != nil {
		t.Fatal(err)
	}
	s.AccountChanged(before, after)
	if s.MayConnect(s.ids["ayse"], "can-1") {
		t.Error("ayse still connects")
	}
	if !slices.Contains(s.told, "can-1") {
		t.Errorf("can's computer was not told: %v", s.told)
	}
}

// The number says whose it is, not the whole email.
func TestGivingDoesNotTellTheEmail(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	s.signUp("ece")
	made := s.want("can", "POST", "/sharing/grants", `{"number":"`+s.number("ece")+`","all":true,"hours":0}`, 201, "")["grants"].([]any)
	for _, list := range [][]any{made, s.sharing("can")["given"].([]any)} {
		if to := list[0].(map[string]any)["to"].(map[string]any); to["name"] != "ece" || to["email"] != "ec***@x.com" {
			t.Errorf("can learns %v", to)
		}
	}
	if to := s.sharing("ece")["received"].([]any)[0].(map[string]any)["to"].(map[string]any); to["email"] != "ece@x.com" {
		t.Errorf("ece sees %v", to)
	}
}
