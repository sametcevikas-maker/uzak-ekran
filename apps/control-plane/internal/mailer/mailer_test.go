package mailer

import (
	"bufio"
	"context"
	"crypto/tls"
	"errors"
	"io"
	"mime"
	"mime/quotedprintable"
	"net"
	"net/http/httptest"
	"net/mail"
	"strings"
	"testing"
)

// server is an SMTP server that takes one mail.
type server struct {
	addr     string
	commands chan string
	mail     chan string
}

func serve(t *testing.T, cert *tls.Certificate) *server {
	t.Helper()
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	s := &server{addr: l.Addr().String(), commands: make(chan string, 50), mail: make(chan string, 1)}
	go func() {
		conn, err := l.Accept()
		if err != nil {
			return
		}
		defer conn.Close()
		r := bufio.NewReader(conn)
		say := func(line string) { io.WriteString(conn, line+"\r\n") }
		say("220 test")
		for {
			line, err := r.ReadString('\n')
			if err != nil {
				return
			}
			line = strings.TrimSpace(line)
			s.commands <- line
			switch verb, _, _ := strings.Cut(line, " "); strings.ToUpper(verb) {
			case "EHLO":
				if _, encrypted := conn.(*tls.Conn); cert != nil && !encrypted {
					say("250-test\r\n250 STARTTLS")
				} else {
					say("250-test\r\n250 AUTH PLAIN")
				}
			case "STARTTLS":
				say("220 go")
				conn = tls.Server(conn, &tls.Config{Certificates: []tls.Certificate{*cert}})
				r = bufio.NewReader(conn)
			case "AUTH":
				say("235 ok")
			case "DATA":
				say("354 go")
				var b strings.Builder
				for {
					l, err := r.ReadString('\n')
					if err != nil {
						return
					}
					if l == ".\r\n" {
						break
					}
					b.WriteString(l)
				}
				s.mail <- b.String()
				say("250 ok")
			case "QUIT":
				say("221 bye")
				return
			default:
				say("250 ok")
			}
		}
	}()
	return s
}

func TestSend(t *testing.T) {
	https := httptest.NewUnstartedServer(nil)
	https.StartTLS()
	defer https.Close()
	s := serve(t, &https.TLS.Certificates[0])
	m, err := New(Options{Addr: s.addr, User: "panel@example.com", Password: "secret"})
	if err != nil {
		t.Fatal(err)
	}
	m.tls.InsecureSkipVerify = true // the test server's own certificate

	if err := m.Send(context.Background(), "ayse@example.com", "Doğrulama kodunuz: 123456", "Merhaba Ayşe,\n\nKodunuz 123456"); err != nil {
		t.Fatal(err)
	}
	got, err := mail.ReadMessage(strings.NewReader(<-s.mail))
	if err != nil {
		t.Fatal(err)
	}
	subject, _ := new(mime.WordDecoder).DecodeHeader(got.Header.Get("Subject"))
	body, _ := io.ReadAll(quotedprintable.NewReader(got.Body))
	if subject != "Doğrulama kodunuz: 123456" || !strings.Contains(string(body), "Merhaba Ayşe,\r\n\r\nKodunuz 123456") {
		t.Errorf("subject %q, body %q", subject, body)
	}
	if from := got.Header.Get("From"); from != `"Uzak Ekran" <panel@example.com>` {
		t.Errorf("From = %s", from)
	}
	close(s.commands)
	encrypted, signedIn := false, false
	for c := range s.commands {
		encrypted = encrypted || c == "STARTTLS"
		if strings.HasPrefix(c, "AUTH") {
			signedIn = true
			if !encrypted {
				t.Error("the password went out before STARTTLS")
			}
		}
	}
	if !signedIn {
		t.Error("did not sign in")
	}
}

func TestNoPlainText(t *testing.T) {
	s := serve(t, nil)
	m, err := New(Options{Addr: s.addr, From: "panel@example.com"})
	if err != nil {
		t.Fatal(err)
	}
	m.host = "mail.example.com" // not on this computer
	if err := m.Send(context.Background(), "ayse@example.com", "s", "t"); !errors.Is(err, ErrNoTLS) {
		t.Errorf("err = %v, want ErrNoTLS", err)
	}
}

func TestNoHeaderInjection(t *testing.T) {
	m, err := New(Options{Addr: "mail.example.com:587", From: "panel@example.com"})
	if err != nil {
		t.Fatal(err)
	}
	b, err := m.message(&mail.Address{Address: "a@example.com"}, "x\r\nBcc: b@example.com", "t")
	if err != nil {
		t.Fatal(err)
	}
	if got, err := mail.ReadMessage(strings.NewReader(string(b))); err != nil || got.Header.Get("Bcc") != "" {
		t.Errorf("Bcc = %q, err = %v", got.Header.Get("Bcc"), err)
	}
}

func TestOptions(t *testing.T) {
	for _, o := range []Options{
		{Addr: "smtp.example.com", From: "a@example.com"},
		{Addr: ":587", From: "a@example.com"},
		{Addr: "smtp.example.com:587"},
		{Addr: "smtp.example.com:587", User: "apikey"},
	} {
		if _, err := New(o); err == nil {
			t.Errorf("%+v was accepted", o)
		}
	}
}
