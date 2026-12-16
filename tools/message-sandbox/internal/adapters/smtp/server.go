// Package smtp is the sandbox's SMTP server: it accepts every message (any AUTH works) and hands it to the app.
package smtp

import (
	"bytes"
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net"
	"time"

	"github.com/emersion/go-sasl"
	gosmtp "github.com/emersion/go-smtp"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/app"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

// MaxMessageBytes is the largest message accepted (10 MiB).
const MaxMessageBytes = 10 << 20

// Receiver stores a decoded email (app.Service).
type Receiver interface {
	ReceiveEmail(ctx context.Context, e app.Email) (domain.Message, error)
}

// Options configure the server.
type Options struct {
	// Hostname is announced in the greeting and EHLO reply.
	Hostname string
	// TLS, when set, offers STARTTLS. It is never required.
	TLS *tls.Config
	// Chaos delays or refuses messages on purpose.
	Chaos app.Chaos
}

// Server is an SMTP server bound to a Receiver.
type Server struct {
	inner *gosmtp.Server
}

// New returns a server; call Serve with a listener.
func New(receiver Receiver, opts Options, log *slog.Logger) *Server {
	s := gosmtp.NewServer(&backend{receiver: receiver, chaos: opts.Chaos, log: log})
	s.Domain = opts.Hostname
	s.MaxMessageBytes = MaxMessageBytes
	s.MaxRecipients = domain.MaxRecipients
	s.AllowInsecureAuth = true // a sandbox: plain-text AUTH over a plain connection is fine
	s.EnableSMTPUTF8 = true
	s.ReadTimeout = time.Minute
	s.WriteTimeout = time.Minute
	s.TLSConfig = opts.TLS
	s.ErrorLog = slogAdapter{log}
	return &Server{inner: s}
}

// Serve accepts connections until Shutdown. It returns nil after a shutdown.
func (s *Server) Serve(l net.Listener) error { return s.inner.Serve(l) }

// Shutdown stops accepting and waits for open sessions (or ctx).
func (s *Server) Shutdown(ctx context.Context) error {
	err := s.inner.Shutdown(ctx)
	if errors.Is(err, gosmtp.ErrServerClosed) {
		return nil
	}
	return err
}

type backend struct {
	receiver Receiver
	chaos    app.Chaos
	log      *slog.Logger
}

func (b *backend) NewSession(*gosmtp.Conn) (gosmtp.Session, error) {
	return &session{backend: b}, nil
}

type session struct {
	*backend
	from string
	to   []string
}

// AuthMechanisms: both common mechanisms, any credentials accepted.
func (s *session) AuthMechanisms() []string { return []string{sasl.Plain, sasl.Login} }

func (s *session) Auth(mech string) (sasl.Server, error) {
	switch mech {
	case sasl.Plain:
		return sasl.NewPlainServer(func(string, string, string) error { return nil }), nil
	case sasl.Login:
		return &loginServer{}, nil
	default:
		return nil, gosmtp.ErrAuthUnknownMechanism
	}
}

func (s *session) Mail(from string, _ *gosmtp.MailOptions) error {
	s.from = from
	return nil
}

func (s *session) Rcpt(to string, _ *gosmtp.RcptOptions) error {
	s.to = append(s.to, to)
	return nil
}

func (s *session) Data(r io.Reader) error {
	var raw bytes.Buffer
	if _, err := raw.ReadFrom(r); err != nil {
		return err
	}

	ctx, cancel := context.WithTimeout(context.Background(), time.Minute+s.chaos.Delay)
	defer cancel()

	if err := s.chaos.Apply(ctx); err != nil {
		s.log.Info("email refused by chaos settings", "recipients", len(s.to))
		return &gosmtp.SMTPError{
			Code:         451,
			EnhancedCode: gosmtp.EnhancedCode{4, 3, 0},
			Message:      "Temporary failure (sandbox chaos), try again later",
		}
	}

	parsed, err := Parse(raw.Bytes())
	if err != nil {
		s.log.Warn("email rejected: not a readable MIME message", "error", err)
		return &gosmtp.SMTPError{Code: 554, EnhancedCode: gosmtp.EnhancedCode{5, 6, 0}, Message: "Message could not be parsed"}
	}

	from := parsed.From
	if from == "" {
		from = s.from
	}
	m, err := s.receiver.ReceiveEmail(ctx, app.Email{From: from, To: s.to, Subject: parsed.Subject, Text: parsed.Text, HTML: parsed.HTML})
	switch {
	case errors.Is(err, domain.ErrInvalid):
		return &gosmtp.SMTPError{Code: 554, EnhancedCode: gosmtp.EnhancedCode{5, 6, 0}, Message: err.Error()}
	case err != nil:
		s.log.Error("storing email failed", "error", err)
		return &gosmtp.SMTPError{Code: 451, EnhancedCode: gosmtp.EnhancedCode{4, 3, 0}, Message: "Could not store the message, try again later"}
	}
	s.log.Info("email received", "id", m.ID, "recipients", len(m.To))
	return nil
}

func (s *session) Reset() {
	s.from = ""
	s.to = nil
}

func (s *session) Logout() error { return nil }

// loginServer is the server side of AUTH LOGIN (asks for a user name, then a password, and accepts any).
type loginServer struct{ step int }

func (l *loginServer) Next(response []byte) ([]byte, bool, error) {
	l.step++
	switch l.step {
	case 1:
		if response != nil { // initial response carried the user name
			l.step++
			return []byte("Password:"), false, nil
		}
		return []byte("Username:"), false, nil
	case 2:
		return []byte("Password:"), false, nil
	default:
		return nil, true, nil
	}
}

type slogAdapter struct{ log *slog.Logger }

func (a slogAdapter) Printf(format string, v ...any) {
	a.log.Debug("smtp", "detail", fmt.Sprintf(format, v...))
}
func (a slogAdapter) Println(v ...any) { a.log.Debug("smtp", "detail", fmt.Sprint(v...)) }
