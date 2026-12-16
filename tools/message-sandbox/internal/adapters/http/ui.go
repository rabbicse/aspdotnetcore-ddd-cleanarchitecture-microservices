package http

import (
	"embed"
	"errors"
	"html/template"
	"net/http"
	"net/url"
	"strings"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

//go:embed templates/*.html
var templateFS embed.FS

// The pages render no script, and an email's HTML is shown only inside a sandboxed iframe (srcdoc, no scripts, no
// same-origin), so a message can never run code in the sandbox's own page.
const pageCSP = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'"

type pages struct {
	inbox   *template.Template
	message *template.Template
}

func mustParsePages() pages {
	funcs := template.FuncMap{
		"join": func(s []string) string { return strings.Join(s, ", ") },
		"when": func(t time.Time) string { return t.UTC().Format("2006-01-02 15:04:05 UTC") },
		"preview": func(m domain.Message) string {
			s := m.Subject
			if s == "" {
				s = m.Text
			}
			s = strings.Join(strings.Fields(s), " ")
			if r := []rune(s); len(r) > 90 {
				s = string(r[:90]) + "…"
			}
			return s
		},
	}
	parse := func(name string) *template.Template {
		return template.Must(template.New("layout.html").Funcs(funcs).ParseFS(templateFS, "templates/layout.html", "templates/"+name))
	}
	return pages{inbox: parse("inbox.html"), message: parse("message.html")}
}

type inboxView struct {
	Filter   domain.Filter
	Messages []domain.Message
	Error    string
}

type messageView struct {
	Message domain.Message
	Back    string
}

func (h *handler) inboxPage(w http.ResponseWriter, r *http.Request) {
	q := r.URL.Query()
	channel, err := domain.ParseChannel(q.Get("channel"))
	view := inboxView{Filter: domain.Filter{To: strings.TrimSpace(q.Get("to")), Channel: channel, Limit: domain.MaxLimit}}
	if err != nil {
		view.Error = "Unknown channel; showing every channel."
	}
	view.Messages, err = h.messages.List(r.Context(), view.Filter)
	if err != nil {
		h.log.Error("listing messages failed", "error", err)
		view.Error = "The message store is unreachable."
	}
	h.render(w, h.pages.inbox, view)
}

func (h *handler) messagePage(w http.ResponseWriter, r *http.Request) {
	m, err := h.messages.Get(r.Context(), r.PathValue("id"))
	if err != nil {
		if errors.Is(err, domain.ErrNotFound) {
			http.Error(w, "message not found", http.StatusNotFound)
			return
		}
		h.log.Error("reading message failed", "error", err)
		http.Error(w, "the message store is unreachable", http.StatusInternalServerError)
		return
	}
	back := "/"
	if ref, err := url.Parse(r.Referer()); err == nil && ref.Host == r.Host && ref.Path == "/" {
		back = ref.RequestURI()
	}
	h.render(w, h.pages.message, messageView{Message: m, Back: back})
}

func (h *handler) clearFromPage(w http.ResponseWriter, r *http.Request) {
	if err := h.messages.Clear(r.Context()); err != nil {
		h.log.Error("clearing messages failed", "error", err)
		http.Error(w, "the message store is unreachable", http.StatusInternalServerError)
		return
	}
	http.Redirect(w, r, "/", http.StatusSeeOther)
}

func (h *handler) render(w http.ResponseWriter, t *template.Template, data any) {
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	w.Header().Set("Content-Security-Policy", pageCSP)
	w.Header().Set("X-Content-Type-Options", "nosniff")
	if err := t.Execute(w, data); err != nil {
		h.log.Error("rendering page failed", "error", err)
	}
}
