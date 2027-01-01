package auth

// Panel accounts added from the panel. Accounts from config (auth.users) and
// from UZEK_ADMIN_EMAIL are "built-in": they are the only ones that can be
// missing from the database, and the panel cannot delete them.

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/mail"
	"regexp"
	"slices"
	"sort"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/companies"
)

const (
	// accountsKey is the settings row that holds the panel-added accounts. A
	// settings row and not a table of its own, so that a control plane from
	// before this feature still opens the database after a rollback.
	accountsKey = "panel_users"

	// guestsKey is the settings row that holds the meeting guests of the main
	// company. Not in the row above: a control plane from before meetings would
	// read them there as members, who may use every computer.
	guestsKey = "meeting_users"

	// companyAccountsKey is the settings row of the accounts a control plane
	// from before companies must not know, since to it every account may use
	// every computer: those of other companies and those that may use only
	// some computers. After a rollback they cannot sign in.
	companyAccountsKey = "company_users"

	// maxAccounts bounds the accounts that are not built in.
	maxAccounts = 5000

	// RoleAdmin accounts run the server: they manage every company.
	RoleAdmin = "admin"
	// RoleCompanyAdmin accounts manage the accounts and computers of their own
	// company.
	RoleCompanyAdmin = "company_admin"
	// RoleMember accounts use the computers they were given.
	RoleMember = "member"
	// RoleMeeting accounts may only take part in meetings: they see no
	// computers. Their tokens are of KindMeeting.
	RoleMeeting = "meeting"

	// maxNameLength bounds an account's name, in characters.
	maxNameLength = 60

	// bcrypt looks at no more than this many bytes.
	maxPasswordBytes = 72
)

var (
	ErrNoStorage    = errors.New("accounts need persistent storage (storage.path)")
	ErrEmailTaken   = errors.New("an account with this email already exists")
	ErrInvalidEmail = errors.New("not a valid email address")
	ErrBadPassword  = errors.New("password must be 8 to 72 bytes long")
	ErrTooMany      = errors.New("too many accounts")
	ErrCompanyFull  = errors.New("this company has as many accounts as it may")
	ErrNotFound     = errors.New("account not found")
	ErrBuiltin      = errors.New("this account is defined on the server and cannot be deleted here")
	ErrBadName      = errors.New("the name is too long")
	ErrBadPhone     = errors.New("not a valid phone number")
	ErrBadRole      = errors.New("the role is admin (main company only), company_admin, member or meeting")
)

// SettingsStore is where panel-added accounts are kept (internal/store).
type SettingsStore interface {
	GetSetting(key string) (string, bool, error)
	// SetSettings saves several settings, all or none.
	SetSettings(values map[string]string) error
}

// Access is what an account may do.
type Access struct {
	Role string
	// AllComputers and Computers are looked at for RoleMember only: managers
	// have every computer of their company, meeting guests none.
	AllComputers bool
	Computers    []string
}

// normalized returns the access as it is stored, for an account of company.
func (a Access) normalized(company string) (Access, error) {
	switch a.Role {
	case RoleAdmin:
		if company != companies.Main {
			return a, ErrBadRole
		}
		return Access{Role: a.Role, AllComputers: true}, nil
	case RoleCompanyAdmin:
		return Access{Role: a.Role, AllComputers: true}, nil
	case RoleMeeting:
		return Access{Role: a.Role}, nil
	case RoleMember:
		if a.AllComputers {
			return Access{Role: a.Role, AllComputers: true}, nil
		}
		ids := slices.Clone(a.Computers)
		slices.Sort(ids)
		return Access{Role: a.Role, Computers: slices.Compact(ids)}, nil
	}
	return a, ErrBadRole
}

type savedAccount struct {
	ID           string    `json:"id"`
	Email        string    `json:"email"`
	Name         string    `json:"name,omitempty"`
	PasswordHash string    `json:"password_hash"`
	CreatedBy    string    `json:"created_by,omitempty"`
	CreatedAt    time.Time `json:"created_at"`
	Phone        string    `json:"phone,omitempty"`
	Unverified   bool      `json:"unverified,omitempty"`
	// PasswordVersion is missing until the password changes for the first time.
	PasswordVersion int `json:"password_version,omitempty"`

	// Role is missing in accounts saved before there were several; the row
	// says what they are. The rest is only looked at in companyAccountsKey.
	Role         string   `json:"role,omitempty"`
	Company      string   `json:"company,omitempty"`
	AllComputers bool     `json:"all_computers,omitempty"`
	Computers    []string `json:"computers,omitempty"`
}

// access returns the company and rights of an account read from a row.
func (a savedAccount) access(row string) (string, Access, error) {
	company, saved := companies.Main, Access{Role: a.Role, AllComputers: true}
	switch row {
	case guestsKey:
		saved.Role = RoleMeeting
	case accountsKey:
		saved.Role = orDefault(a.Role, RoleMember)
	default:
		company = orDefault(a.Company, companies.Main)
		saved.AllComputers, saved.Computers = a.AllComputers, a.Computers
	}
	out, err := saved.normalized(company)
	return company, out, err
}

// row is the settings row that holds an account.
func (u *User) row() string {
	switch {
	case u.Company != companies.Main || u.Role == RoleMember && !u.AllComputers:
		return companyAccountsKey
	case u.Role == RoleMeeting:
		return guestsKey
	}
	return accountsKey
}

// Load reads the accounts saved from the panel and keeps settings for later
// changes. On an error nothing is kept, so that a list that cannot be read is
// never overwritten. A saved account whose email is also built in is ignored.
func (s *UserStore) Load(settings SettingsStore, log *zap.SugaredLogger) (int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if err := s.loadTwoFactor(settings); err != nil {
		return 0, err
	}
	// The strictest row first: should an email be in two rows, it counts.
	rows := []string{companyAccountsKey, accountsKey, guestsKey}
	saved := map[string][]savedAccount{}
	for _, key := range rows {
		raw, found, err := settings.GetSetting(key)
		if err != nil {
			return 0, err
		}
		if !found {
			continue
		}
		var list []savedAccount
		if err := json.Unmarshal([]byte(raw), &list); err != nil {
			return 0, fmt.Errorf("saved accounts (%s): %w", key, err)
		}
		saved[key] = list
	}

	s.settings = settings
	n := 0
	for _, row := range rows {
		for _, a := range saved[row] {
			email := normalizeEmail(a.Email)
			company, access, err := a.access(row)
			if _, taken := s.byEmail[email]; taken || email == "" || a.ID == "" || err != nil {
				log.Warnw("Saved panel account ignored", "email", email, "error", err)
				continue
			}
			u := &User{
				ID: a.ID, Email: email, Name: orDefault(a.Name, email), Company: company,
				CreatedBy: a.CreatedBy, CreatedAt: &a.CreatedAt, passwordHash: []byte(a.PasswordHash),
				Phone: a.Phone, Unverified: a.Unverified, passwordVersion: a.PasswordVersion,
			}
			u.set(access)
			s.addSaved(u)
			n++
		}
	}
	return n, nil
}

func (u *User) set(a Access) {
	u.Role, u.AllComputers, u.Computers = a.Role, a.AllComputers, a.Computers
}

// save writes the panel-added accounts, and every second step; the caller holds
// s.mu.
func (s *UserStore) save() error {
	rows := map[string][]savedAccount{accountsKey: {}, guestsKey: {}, companyAccountsKey: {}}
	for _, u := range s.byID {
		if u.Builtin {
			continue
		}
		a := savedAccount{
			ID: u.ID, Email: u.Email, PasswordHash: string(u.passwordHash), CreatedBy: u.CreatedBy,
			Role: u.Role, Company: u.Company, AllComputers: u.AllComputers, Computers: u.Computers,
			Phone: u.Phone, Unverified: u.Unverified, PasswordVersion: u.passwordVersion,
		}
		if u.Name != u.Email {
			a.Name = u.Name
		}
		if u.CreatedAt != nil {
			a.CreatedAt = *u.CreatedAt
		}
		rows[u.row()] = append(rows[u.row()], a)
	}
	values := map[string]string{}
	for key, saved := range rows {
		sort.Slice(saved, func(i, j int) bool { return saved[i].Email < saved[j].Email })
		raw, err := json.Marshal(saved)
		if err != nil {
			return err
		}
		values[key] = string(raw)
	}
	second, err := s.twoFactorRow()
	if err != nil {
		return err
	}
	values[twoFactorKey] = second
	if err := s.settings.SetSettings(values); err != nil {
		return fmt.Errorf("saving accounts: %w", err)
	}
	return nil
}

// CanStore reports whether accounts can be added and deleted.
func (s *UserStore) CanStore() bool {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.settings != nil
}

// List returns every account: built-in ones first, then by email.
func (s *UserStore) List() []*User {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]*User, 0, len(s.byID))
	for _, u := range s.byID {
		out = append(out, u)
	}
	sort.Slice(out, func(i, j int) bool {
		if out[i].Builtin != out[j].Builtin {
			return out[i].Builtin
		}
		return out[i].Email < out[j].Email
	})
	return out
}

// in counts the accounts of a company.
func (s *UserStore) in(company string) int {
	s.mu.RLock()
	defer s.mu.RUnlock()
	n := 0
	for _, u := range s.byID {
		if u.Company == company {
			n++
		}
	}
	return n
}

// NewAccount is an account to add.
type NewAccount struct {
	Email    string
	Password string
	// Name is what others see in meetings; the email when empty.
	Name string
	// Company is companies.Main when empty.
	Company string
	// Access of an account without a role is that of a member.
	Access
	CreatedBy string
	// Phone may be empty.
	Phone string
	// Unverified: nobody has shown yet that the email is theirs.
	Unverified bool
}

func goodEmail(email string) bool {
	addr, err := mail.ParseAddress(email)
	return err == nil && addr.Address == email && len(email) <= 254
}

func goodPassword(password string) bool {
	return len(password) >= 8 && len(password) <= maxPasswordBytes
}

// cleanName returns a person's name as it is stored.
func cleanName(name string) (string, error) {
	name = strings.Join(strings.Fields(name), " ")
	if utf8.RuneCountInString(name) > maxNameLength {
		return "", ErrBadName
	}
	return name, nil
}

// phonePattern is loose on purpose: people write numbers in many ways.
var phonePattern = regexp.MustCompile(`^\+?[0-9][0-9 ()/.-]{5,22}[0-9]$`)

// Add creates an account.
func (s *UserStore) Add(a NewAccount) (*User, error) {
	u, err := prepare(a)
	if err != nil {
		return nil, err
	}
	return u, s.insert(u, nil)
}

// prepare checks an account to add and hashes its password. Its ID is random,
// not derived from the email, so tokens of a deleted account stay dead when
// the email is added again.
func prepare(a NewAccount) (*User, error) {
	email, password := normalizeEmail(a.Email), a.Password
	name, err := cleanName(a.Name)
	if err != nil {
		return nil, err
	}
	if !goodEmail(email) {
		return nil, ErrInvalidEmail
	}
	if !goodPassword(password) {
		return nil, ErrBadPassword
	}
	phone := strings.TrimSpace(a.Phone)
	if phone != "" && !phonePattern.MatchString(phone) {
		return nil, ErrBadPhone
	}
	company := orDefault(a.Company, companies.Main)
	a.Role = orDefault(a.Role, RoleMember)
	access, err := a.Access.normalized(company)
	if err != nil {
		return nil, err
	}
	hash, err := HashPassword(password) // slow on purpose: outside the lock
	if err != nil {
		return nil, err
	}
	id := make([]byte, 8)
	if _, err := rand.Read(id); err != nil {
		return nil, err
	}
	u := &User{
		ID: "u_" + hex.EncodeToString(id), Email: email, Name: orDefault(name, email), Company: company,
		CreatedBy: a.CreatedBy, passwordHash: []byte(hash), Phone: phone, Unverified: a.Unverified,
	}
	u.set(access)
	return u, nil
}

// insert saves an account from prepare. An account with the same email is in
// the way unless it is over, which is deleted then.
func (s *UserStore) insert(u, over *User) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.settings == nil {
		return ErrNoStorage
	}
	if has, taken := s.byEmail[u.Email]; taken && has != over {
		return ErrEmailTaken
	}
	added := 0
	for _, u := range s.byID {
		if !u.Builtin {
			added++
		}
	}
	if added >= maxAccounts {
		return ErrTooMany
	}
	now := time.Now().UTC()
	u.CreatedAt = &now
	if over != nil {
		delete(s.byID, over.ID)
	}
	s.add(u)
	if err := s.save(); err != nil {
		delete(s.byEmail, u.Email)
		delete(s.byID, u.ID)
		if over != nil {
			s.add(over)
		}
		return err
	}
	return nil
}

// Taken reports whether there is an account with this email.
func (s *UserStore) Taken(email string) bool {
	_, taken := s.byAddress(email)
	return taken
}

// addedByOthers reports whether somebody else made the account, and its email
// was never shown to be theirs who uses it.
func (u *User) addedByOthers() bool { return u.Unverified && u.CreatedBy != "" }

// Change is what to change about an account. What is nil stays as it is.
type Change struct {
	// Name may be empty: the account has none then.
	Name    *string
	Company *string
	Access  *Access
}

// Update changes a panel-added account. One that moves to another company loses
// the computers it was given; Access, when set, is its access there. Update
// returns the account as it was and as it is now.
func (s *UserStore) Update(id string, c Change) (before, after *User, err error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	before, ok := s.byID[id]
	switch {
	case !ok:
		return nil, nil, ErrNotFound
	case before.Builtin:
		return nil, nil, ErrBuiltin
	case s.settings == nil:
		return nil, nil, ErrNoStorage
	}
	changed := *before
	if c.Name != nil {
		name, err := cleanName(*c.Name)
		if err != nil {
			return nil, nil, err
		}
		changed.Name = orDefault(name, changed.Email)
	}
	access := Access{Role: before.Role, AllComputers: before.AllComputers, Computers: before.Computers}
	if c.Company != nil && *c.Company != before.Company {
		changed.Company = *c.Company
		access.Computers = nil
	}
	if c.Access != nil {
		access = *c.Access
	}
	if access, err = access.normalized(changed.Company); err != nil {
		return nil, nil, err
	}
	changed.set(access)
	s.add(&changed)
	if err := s.save(); err != nil {
		s.add(before)
		return nil, nil, err
	}
	return before, &changed, nil
}

// ForgetComputer takes a computer that was deleted, or moved to another
// company, out of what accounts may use.
func (s *UserStore) ForgetComputer(nodeID string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	var before []*User
	for _, u := range s.byID {
		if slices.Contains(u.Computers, nodeID) {
			before = append(before, u)
		}
	}
	if len(before) == 0 {
		return nil
	}
	for _, u := range before {
		changed := *u
		changed.Computers = slices.DeleteFunc(slices.Clone(u.Computers), func(id string) bool { return id == nodeID })
		s.add(&changed)
	}
	if err := s.save(); err != nil {
		for _, u := range before {
			s.add(u)
		}
		return err
	}
	return nil
}

// Remove deletes a panel-added account.
func (s *UserStore) Remove(id string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	u, ok := s.byID[id]
	if !ok {
		return ErrNotFound
	}
	if u.Builtin {
		return ErrBuiltin
	}
	if s.settings == nil {
		return ErrNoStorage
	}
	delete(s.byEmail, u.Email)
	delete(s.byID, u.ID)
	if err := s.save(); err != nil {
		s.add(u)
		return err
	}
	return nil
}

// AccountOptions is what the account routes need to know from elsewhere.
type AccountOptions struct {
	Companies *companies.Store
	// NodeCompany returns the company of a computer, false for an unknown one.
	NodeCompany func(nodeID string) (string, bool)
	// Room reports whether a company that has some accounts may get one more.
	// Nil: always.
	Room func(company string, has int) bool
	// Changed is called after an account was added (before is nil), changed, or
	// was deleted (after is nil). It closes what the account may no longer use,
	// and tells the others.
	Changed func(before, after *User)
	// Mail tells people that an admin turned their two-step sign-in off.
	Mail Mail
	Log  *zap.SugaredLogger
}

// RegisterAccountRoutes mounts /auth/users on the given group: an admin
// manages every account, a company's admin those of the company, and everybody
// else sees only their own.
func RegisterAccountRoutes(g *gin.RouterGroup, m *Manager, users *UserStore, o AccountOptions) {
	r := g.Group("/auth/users", m.GinMiddleware(), RequireKind(KindUser))
	log := o.Log

	// caller is the signed-in account as the store knows it now, not as the
	// token described it.
	caller := func(c *gin.Context) (*User, bool) {
		v, _ := c.Get(CtxClaims)
		u, ok := users.Get(v.(*Claims).Subject)
		if !ok {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
		}
		return u, ok
	}
	notAdmin := func(c *gin.Context) {
		c.JSON(http.StatusForbidden, gin.H{"error": "only an admin may manage accounts", "code": "not_admin"})
	}
	manager := func(c *gin.Context) (*User, bool) {
		u, ok := caller(c)
		if ok && !u.Manages(u.Company) {
			notAdmin(c)
			return nil, false
		}
		return u, ok
	}
	fail := func(c *gin.Context, err error) {
		status, code := http.StatusInternalServerError, "storage"
		switch {
		case errors.Is(err, ErrNoStorage):
			status, code = http.StatusConflict, "storage_required"
		case errors.Is(err, ErrEmailTaken):
			status, code = http.StatusConflict, "email_taken"
		case errors.Is(err, ErrInvalidEmail):
			status, code = http.StatusBadRequest, "invalid_email"
		case errors.Is(err, ErrBadPassword):
			status, code = http.StatusBadRequest, "bad_password"
		case errors.Is(err, ErrBadName):
			status, code = http.StatusBadRequest, "bad_name"
		case errors.Is(err, ErrBadRole):
			status, code = http.StatusBadRequest, "bad_role"
		case errors.Is(err, ErrTooMany):
			status, code = http.StatusConflict, "too_many"
		case errors.Is(err, ErrCompanyFull):
			status, code = http.StatusConflict, "too_many_accounts"
		case errors.Is(err, ErrNotFound):
			status, code = http.StatusNotFound, "account_not_found"
		case errors.Is(err, ErrBuiltin):
			status, code = http.StatusConflict, "builtin_account"
		case errors.Is(err, errNotOn):
			status, code = http.StatusConflict, "not_on"
		case errors.Is(err, companies.ErrNotFound):
			status, code = http.StatusNotFound, "company_not_found"
		default:
			log.Errorw("Account change failed", "error", err)
			c.JSON(status, gin.H{"error": "database error", "code": code})
			return
		}
		c.JSON(status, gin.H{"error": err.Error(), "code": code})
	}

	// managed is the account in the path, if by may change it. own: also by's.
	managed := func(c *gin.Context, by *User, own bool) (*User, bool) {
		u, ok := users.Get(c.Param("id"))
		switch {
		case !ok || !by.Manages(u.Company):
			fail(c, ErrNotFound)
		case u.Builtin:
			fail(c, ErrBuiltin)
		case u.ID == by.ID && !own:
			c.JSON(http.StatusConflict, gin.H{"error": "nobody changes what they may do, or deletes themselves", "code": "own_account"})
		case u.Operator() && !by.Operator():
			notAdmin(c)
		default:
			return u, true
		}
		return nil, false
	}

	type accessJSON struct {
		// Role is RoleMember when empty.
		Role         string   `json:"role"`
		AllComputers bool     `json:"all_computers"`
		Computers    []string `json:"computers"`
	}
	// given reports whether a request says anything about access.
	given := func(a accessJSON) bool { return a.Role != "" || a.AllComputers || a.Computers != nil }
	// access checks what by wants to allow an account of company.
	access := func(c *gin.Context, by *User, company string, a accessJSON) (Access, bool) {
		a.Role = orDefault(a.Role, RoleMember)
		if a.Role == RoleAdmin && !by.Operator() {
			notAdmin(c)
			return Access{}, false
		}
		if a.Role == RoleMember && !a.AllComputers {
			for _, id := range a.Computers {
				if of, ok := o.NodeCompany(id); !ok || of != company {
					c.JSON(http.StatusBadRequest, gin.H{"error": "not a computer of this company: " + id, "code": "bad_computer"})
					return Access{}, false
				}
			}
		}
		return Access{Role: a.Role, AllComputers: a.AllComputers, Computers: a.Computers}, true
	}

	r.GET("", func(c *gin.Context) {
		by, ok := caller(c)
		if !ok {
			return
		}
		list := slices.DeleteFunc(users.List(), func(u *User) bool { return u.ID != by.ID && !by.Manages(u.Company) })
		c.JSON(http.StatusOK, gin.H{"users": list, "can_manage": by.Manages(by.Company), "available": users.CanStore()})
	})

	r.POST("", func(c *gin.Context) {
		by, ok := manager(c)
		if !ok {
			return
		}
		var req struct {
			Email    string `json:"email" binding:"required"`
			Password string `json:"password" binding:"required"`
			Name     string `json:"name"`
			// Company is the caller's own when empty.
			Company string `json:"company"`
			accessJSON
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "email and password are required"})
			return
		}
		company := orDefault(req.Company, by.Company)
		o.Companies.Edit.Lock()
		defer o.Companies.Edit.Unlock()
		if by, ok = manager(c); !ok { // they may have left meanwhile
			return
		}
		if firm, ok := o.Companies.Get(company); !ok || !by.Manages(company) || firm.SignedUp && company != by.Company {
			fail(c, companies.ErrNotFound)
			return
		}
		a, ok := access(c, by, company, req.accessJSON)
		if !ok {
			return
		}
		if o.Room != nil && !o.Room(company, users.in(company)) {
			fail(c, ErrCompanyFull)
			return
		}
		u, err := users.Add(NewAccount{
			Email: req.Email, Password: req.Password, Name: req.Name, Company: company, Access: a, CreatedBy: by.Email,
			// Who runs the server may vouch for an email. To others it is theirs
			// to give only once its owner has shown it.
			Unverified: !by.Operator(),
		})
		if err != nil {
			fail(c, err)
			return
		}
		if o.Changed != nil {
			o.Changed(nil, u)
		}
		log.Infow("Panel account added", "account", u.ID, "company", company, "role", u.Role, "by", by.ID)
		c.JSON(http.StatusCreated, gin.H{"user": u})
	})

	// What a request leaves out stays as it is. An admin may give their own
	// account a name, and only that.
	r.PUT("/:id", func(c *gin.Context) {
		by, ok := manager(c)
		if !ok {
			return
		}
		var req struct {
			Name    *string `json:"name"`
			Company *string `json:"company"`
			accessJSON
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
			return
		}
		o.Companies.Edit.Lock()
		defer o.Companies.Edit.Unlock()
		if by, ok = manager(c); !ok {
			return
		}
		u, ok := managed(c, by, req.Company == nil && !given(req.accessJSON))
		if !ok {
			return
		}
		change := Change{Name: req.Name, Company: req.Company}
		company := u.Company
		if req.Company != nil {
			company = *req.Company
			if _, ok := o.Companies.Get(company); !ok || !by.Manages(company) {
				fail(c, companies.ErrNotFound)
				return
			}
			// Who runs the server neither puts anybody among the computers of
			// people who signed up, nor takes those people away from them.
			if company != u.Company && (o.Companies.SignedUp(company) || o.Companies.SignedUp(u.Company)) {
				c.JSON(http.StatusConflict, gin.H{"error": "those who signed up keep a company of their own", "code": "signed_up"})
				return
			}
		}
		if given(req.accessJSON) {
			a, ok := access(c, by, company, req.accessJSON)
			if !ok {
				return
			}
			change.Access = &a
		}
		before, after, err := users.Update(u.ID, change)
		if err != nil {
			fail(c, err)
			return
		}
		if o.Changed != nil {
			o.Changed(before, after)
		}
		log.Infow("Panel account changed", "account", u.ID, "company", after.Company, "role", after.Role, "all_computers", after.AllComputers, "computers", len(after.Computers), "by", by.ID)
		c.JSON(http.StatusOK, gin.H{"user": after})
	})

	r.DELETE("/:id", func(c *gin.Context) {
		// Checked and deleted in one go: an admin who leaves at the same moment
		// must not take the company's other admin along.
		by, u, ok := func() (*User, *User, bool) {
			o.Companies.Edit.Lock()
			defer o.Companies.Edit.Unlock()
			by, ok := manager(c)
			if !ok {
				return nil, nil, false
			}
			u, ok := managed(c, by, false)
			if !ok {
				return nil, nil, false
			}
			if err := users.Remove(u.ID); err != nil {
				fail(c, err)
				return nil, nil, false
			}
			return by, u, true
		}()
		if !ok {
			return
		}
		if o.Changed != nil {
			o.Changed(u, nil)
		}
		log.Infow("Panel account deleted", "account", u.ID, "by", by.ID)
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})
	// Somebody lost the phone and the recovery codes. They still need their
	// password; an admin does it for themselves in the settings, with a code.
	r.DELETE("/:id/two-factor", func(c *gin.Context) {
		by, ok := manager(c)
		if !ok {
			return
		}
		u, ok := managed(c, by, false)
		if !ok {
			return
		}
		u, err := users.turnOff(u.ID)
		if err != nil {
			fail(c, err)
			return
		}
		o.Mail.twoFactorChanged(o.Log, u)
		log.Infow("Two-step sign-in changed", "account", u.ID, "on", false, "by", by.ID)
		c.JSON(http.StatusOK, gin.H{"user": u})
	})
}
