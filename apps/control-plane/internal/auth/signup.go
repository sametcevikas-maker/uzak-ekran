package auth

// Signing up (ADR-017): somebody makes an account of their own with an email
// and becomes the admin of a company of their own. What was on the server
// before stays out of their reach, and what they add out of everybody else's.

import (
	"context"
	"errors"
	"net/http"
	"strings"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/limit"
)

const (
	limitWindow = time.Hour
	// Sign-ups in an hour. The last bounds the mail and the password hashing
	// strangers can cause, whatever addresses they come from.
	signUpsPerEmail   = 3
	signUpsPerAddress = 10
	signUpsInAll      = 100
)

var (
	errNoName    = errors.New("a name is required")
	errNoCompany = errors.New("a company name is required")
)

// SignUpOptions configure RegisterSignUpRoutes.
type SignUpOptions struct {
	// Open lets people sign up.
	Open      bool
	Companies *companies.Store
	// Mail sends the code that shows an email is theirs. Nil: accounts are made
	// at once and marked unverified.
	Mail func(ctx context.Context, to, subject, text string) error
	// Notice is shown to people before they sign up.
	Notice Notice
	// Added is called with every new account.
	Added func(*User)
	// Removed is called with an account somebody else had made for the email of
	// a new one.
	Removed func(*User)
	Log     *zap.SugaredLogger
}

const signature = "\n\nUzak Ekran"

// Mails repeat nothing that a stranger typed: whoever asks for one chooses who
// gets it. over, when not nil, is the account that signing up replaces.
func codeMail(over *User, code string) (subject, text string) {
	note := ""
	if over != nil {
		note = "\n\nBu e-posta adresine " + over.CreatedBy + " bir hesap açmış. Kodu girerseniz o hesap silinir ve yerine yalnız size ait yeni bir hesap açılır. O hesabı kullanmak istiyorsanız kodu girmeyin, panelin giriş ekranında \"Şifremi unuttum\"u seçin."
	}
	return "Uzak Ekran doğrulama kodunuz: " + code,
		"Merhaba,\n\nUzak Ekran üyeliğinizi tamamlamak için bu kodu girin:\n\n    " + code +
			"\n\nKod " + codeMinutes + " dakika geçerlidir. Üye olmak isteyen siz değilseniz bu iletiyi silin; kod girilmeden hesap açılmaz." + note + signature
}

func takenMail() (subject, text string) {
	return "Uzak Ekran hesabınız zaten var",
		"Bu e-posta adresiyle yeniden üye olunmak istendi. Adresinizin zaten bir hesabı var: panelde \"Giriş yap\"ı seçip şifrenizle girebilirsiniz.\n\nBunu isteyen siz değilseniz bir şey yapmanız gerekmez; hesabınızda bir şey değişmedi." + signature
}

// RegisterSignUpRoutes mounts, for anybody:
//
//	GET  /auth/signup         {open, verify, reset, notice}
//	GET  /auth/notice         {text}
//	POST /auth/signup         {kind, name, email, password, phone, company}
//	POST /auth/signup/verify  {id, code}
//
// With mail the POST answers {id} and the account is made when the code comes
// back. Without, it answers like a sign-in.
func RegisterSignUpRoutes(g *gin.RouterGroup, m *Manager, users *UserStore, o SignUpOptions) {
	waiting := newWaiting()
	perEmail := limit.New(signUpsPerEmail, limitWindow)
	perAddress := limit.New(signUpsPerAddress, limitWindow)
	inAll := limit.New(signUpsInAll, limitWindow)

	open := func() bool { return o.Open && users.CanStore() && o.Companies.CanStore() }

	fail := func(c *gin.Context, err error) {
		for _, known := range []struct {
			err    error
			status int
			code   string
		}{
			{errNoName, http.StatusBadRequest, "name_required"},
			{errNoCompany, http.StatusBadRequest, "company_required"},
			{ErrEmailTaken, http.StatusConflict, "email_taken"},
			{ErrInvalidEmail, http.StatusBadRequest, "invalid_email"},
			{ErrBadPassword, http.StatusBadRequest, "bad_password"},
			{ErrBadName, http.StatusBadRequest, "bad_name"},
			{ErrBadPhone, http.StatusBadRequest, "bad_phone"},
			{companies.ErrBadName, http.StatusBadRequest, "bad_company"},
			{companies.ErrBadKind, http.StatusBadRequest, "bad_kind"},
			{ErrTooMany, http.StatusServiceUnavailable, "too_many"},
			{companies.ErrTooMany, http.StatusServiceUnavailable, "too_many"},
		} {
			if errors.Is(err, known.err) {
				c.JSON(known.status, gin.H{"error": known.err.Error(), "code": known.code})
				return
			}
		}
		o.Log.Errorw("Sign-up failed", "error", err)
		c.JSON(http.StatusInternalServerError, gin.H{"error": "database error", "code": "storage"})
	}

	// create makes the company and its admin, and signs them in.
	create := func(c *gin.Context, p *pending) {
		var over *User
		err := func() error {
			o.Companies.Edit.Lock()
			defer o.Companies.Edit.Unlock()
			if u, taken := users.byAddress(p.user.Email); taken {
				if p.user.Unverified || !u.addedByOthers() {
					return ErrEmailTaken
				}
				over = u
			}
			company, err := o.Companies.SignUp(p.company, p.kind, p.user.Email)
			if err != nil {
				return err
			}
			p.user.Company = company.ID
			if err := users.insert(p.user, over); err != nil {
				return errors.Join(err, o.Companies.Remove(company.ID))
			}
			return nil
		}()
		if err != nil {
			fail(c, err)
			return
		}
		if over != nil {
			o.Log.Infow("An account made for somebody's email gave way to their own", "account", over.ID, "company", over.Company)
			if o.Removed != nil {
				o.Removed(over)
			}
		}
		if o.Added != nil {
			o.Added(p.user)
		}
		o.Log.Infow("Somebody signed up", "account", p.user.ID, "company", p.user.Company, "kind", p.kind, "verified", !p.user.Unverified)
		pair, err := m.GenerateUserToken(p.user)
		if err != nil {
			c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
			return
		}
		c.JSON(http.StatusCreated, tokenResponse(pair, p.user))
	}

	g.GET("/auth/signup", func(c *gin.Context) {
		c.JSON(http.StatusOK, gin.H{
			"open":   open(),
			"verify": o.Mail != nil,
			"reset":  o.Mail != nil && users.CanStore(),
			"notice": o.Notice.Text() != "",
		})
	})
	g.GET("/auth/notice", o.Notice.handle)

	g.POST("/auth/signup", func(c *gin.Context) {
		if !open() {
			c.JSON(http.StatusForbidden, gin.H{"error": "signing up is turned off", "code": "signup_closed"})
			return
		}
		var req struct {
			Kind     string `json:"kind"`
			Name     string `json:"name"`
			Email    string `json:"email"`
			Password string `json:"password"`
			Phone    string `json:"phone"`
			Company  string `json:"company"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
			return
		}
		req.Name, req.Company = strings.TrimSpace(req.Name), strings.TrimSpace(req.Company)
		switch req.Kind {
		case companies.KindPersonal:
			req.Company = req.Name
		case companies.KindCompany:
			if req.Company == "" {
				fail(c, errNoCompany)
				return
			}
			if err := companies.CheckName(req.Company); err != nil {
				fail(c, err)
				return
			}
		default:
			fail(c, companies.ErrBadKind)
			return
		}
		if req.Name == "" {
			fail(c, errNoName)
			return
		}

		address := limit.Address(c.ClientIP())
		if perAddress.Blocked(address) || inAll.Blocked("") {
			o.Log.Warnw("Too many sign-ups", "ip", address)
			c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many sign-ups, try again later", "code": "too_many_signups"})
			return
		}
		perAddress.Add(address)
		inAll.Add("")

		u, err := prepare(NewAccount{
			Email: req.Email, Password: req.Password, Name: req.Name, Phone: req.Phone,
			Access: Access{Role: RoleCompanyAdmin}, Unverified: o.Mail == nil,
		})
		if err != nil {
			fail(c, err)
			return
		}
		p := &pending{user: u, company: req.Company, kind: req.Kind}
		if o.Mail == nil {
			create(c, p)
			return
		}

		// From here on the answer is the same whether the email has an account
		// or not: only its owner learns that, by mail.
		if perEmail.Blocked(u.Email) {
			c.JSON(http.StatusTooManyRequests, gin.H{"error": "too many codes for this email, try again later", "code": "too_many_codes"})
			return
		}
		perEmail.Add(u.Email)
		var subject, text string
		has, taken := users.byAddress(u.Email)
		if taken && !has.addedByOthers() {
			p.user = nil
			subject, text = takenMail()
		} else {
			if p.code, err = newCode(); err != nil {
				fail(c, err)
				return
			}
			subject, text = codeMail(has, p.code)
		}
		id, err := waiting.keep(p)
		if err != nil {
			fail(c, err)
			return
		}
		if err := o.Mail(c.Request.Context(), u.Email, subject, text); err != nil {
			waiting.drop(id)
			o.Log.Errorw("Could not send a sign-up code", "error", err)
			c.JSON(http.StatusBadGateway, gin.H{"error": "the mail could not be sent", "code": "mail_failed"})
			return
		}
		c.JSON(http.StatusAccepted, gin.H{"id": id, "expires_in": int(codeTTL.Seconds())})
	})

	g.POST("/auth/signup/verify", func(c *gin.Context) {
		var req struct {
			ID   string `json:"id" binding:"required"`
			Code string `json:"code" binding:"required"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "id and code are required", "code": "bad_request"})
			return
		}
		p, known := waiting.take(req.ID, strings.Join(strings.Fields(req.Code), ""))
		switch {
		case !open():
			c.JSON(http.StatusForbidden, gin.H{"error": "signing up is turned off", "code": "signup_closed"})
		case !known:
			c.JSON(http.StatusGone, gin.H{"error": "the code is no longer valid", "code": "code_expired"})
		case p == nil:
			c.JSON(http.StatusBadRequest, gin.H{"error": "wrong code", "code": "bad_code"})
		default:
			create(c, p)
		}
	})
}
