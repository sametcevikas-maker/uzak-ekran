package auth

import (
	"context"
	"time"

	"go.uber.org/zap"
)

// mailTimeout bounds the mails nobody waits for.
const mailTimeout = time.Minute

// Mail sends a mail. Nil where the server has no mail settings.
type Mail func(ctx context.Context, to, subject, text string) error

// later sends a mail without letting anybody wait: how long it takes, or that
// it failed, would tell a stranger that the email has an account.
func (send Mail) later(log *zap.SugaredLogger, to, subject, text string) {
	if send == nil {
		return
	}
	go func() {
		ctx, cancel := context.WithTimeout(context.Background(), mailTimeout)
		defer cancel()
		if err := send(ctx, to, subject, text); err != nil {
			log.Errorw("Could not send a mail about an account", "error", err)
		}
	}()
}

const signature = "\n\nUzak Ekran"
