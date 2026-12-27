// Package mailer sends plain text mail through an SMTP server.
package mailer

import (
	"bytes"
	"context"
	"crypto/rand"
	"crypto/tls"
	"encoding/hex"
	"errors"
	"fmt"
	"mime"
	"mime/quotedprintable"
	"net"
	"net/mail"
	"net/smtp"
	"strings"
	"time"
)

const (
	// implicitTLS is the port where TLS starts before SMTP does. Everywhere
	// else the server has to offer STARTTLS.
	implicitTLS = "465"

	timeout = 20 * time.Second
)

// ErrNoTLS: the password and the mail would have gone out unencrypted.
var ErrNoTLS = errors.New("the mail server does not offer STARTTLS")

// Options say which server to use.
type Options struct {
	// Addr is host:port, such as smtp.gmail.com:587.
	Addr string
	// User and Password sign in to the server; no User, no sign-in.
	User     string
	Password string
	// From is the sender, "name@host" or "Uzak Ekran <name@host>". Empty means
	// User.
	From string
}

// Mailer sends mail. It keeps no connection open: mail is rare here.
type Mailer struct {
	o    Options
	host string
	port string
	from *mail.Address
	// tls is what a test changes to trust its own server.
	tls *tls.Config
}

// New checks the options. It does not connect.
func New(o Options) (*Mailer, error) {
	host, port, err := net.SplitHostPort(o.Addr)
	if err != nil || host == "" || port == "" {
		return nil, fmt.Errorf("mail server %q is not host:port", o.Addr)
	}
	if o.From == "" {
		o.From = o.User
	}
	from, err := mail.ParseAddress(o.From)
	if err != nil {
		return nil, fmt.Errorf("mail sender %q: %w", o.From, err)
	}
	if from.Name == "" {
		from.Name = "Uzak Ekran"
	}
	return &Mailer{o: o, host: host, port: port, from: from, tls: &tls.Config{ServerName: host, MinVersion: tls.VersionTLS12}}, nil
}

// Send delivers one mail to the server, or says why not.
func (m *Mailer) Send(ctx context.Context, to, subject, text string) error {
	rcpt, err := mail.ParseAddress(to)
	if err != nil {
		return err
	}
	msg, err := m.message(rcpt, subject, text)
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	conn, err := (&net.Dialer{}).DialContext(ctx, "tcp", m.o.Addr)
	if err != nil {
		return err
	}
	defer conn.Close()
	if deadline, ok := ctx.Deadline(); ok {
		if err := conn.SetDeadline(deadline); err != nil {
			return err
		}
	}
	if m.port == implicitTLS {
		conn = tls.Client(conn, m.tls)
	}
	c, err := smtp.NewClient(conn, m.host)
	if err != nil {
		return err
	}
	defer c.Close()
	if m.port != implicitTLS {
		if ok, _ := c.Extension("STARTTLS"); ok {
			if err := c.StartTLS(m.tls); err != nil {
				return err
			}
		} else if !loopback(m.host) {
			return ErrNoTLS
		}
	}
	if m.o.User != "" {
		if err := c.Auth(smtp.PlainAuth("", m.o.User, m.o.Password, m.host)); err != nil {
			return err
		}
	}
	if err := c.Mail(m.from.Address); err != nil {
		return err
	}
	if err := c.Rcpt(rcpt.Address); err != nil {
		return err
	}
	w, err := c.Data()
	if err != nil {
		return err
	}
	if _, err := w.Write(msg); err != nil {
		return err
	}
	if err := w.Close(); err != nil {
		return err
	}
	// The server has taken the mail: a rude goodbye changes nothing.
	_ = c.Quit()
	return nil
}

func loopback(host string) bool {
	ip := net.ParseIP(host)
	return host == "localhost" || ip != nil && ip.IsLoopback()
}

// message builds the mail. Everything outside ASCII is encoded, and with it
// any line break in the subject.
func (m *Mailer) message(to *mail.Address, subject, text string) ([]byte, error) {
	id := make([]byte, 12)
	if _, err := rand.Read(id); err != nil {
		return nil, err
	}
	_, domain, _ := strings.Cut(m.from.Address, "@")
	var b bytes.Buffer
	for _, h := range [][2]string{
		{"From", m.from.String()},
		{"To", to.String()},
		{"Subject", mime.QEncoding.Encode("utf-8", subject)},
		{"Date", time.Now().Format(time.RFC1123Z)},
		{"Message-ID", "<" + hex.EncodeToString(id) + "@" + domain + ">"},
		{"Auto-Submitted", "auto-generated"},
		{"MIME-Version", "1.0"},
		{"Content-Type", "text/plain; charset=utf-8"},
		{"Content-Transfer-Encoding", "quoted-printable"},
	} {
		fmt.Fprintf(&b, "%s: %s\r\n", h[0], h[1])
	}
	b.WriteString("\r\n")
	w := quotedprintable.NewWriter(&b)
	if _, err := w.Write([]byte(strings.ReplaceAll(text, "\n", "\r\n"))); err != nil {
		return nil, err
	}
	if err := w.Close(); err != nil {
		return nil, err
	}
	return b.Bytes(), nil
}
