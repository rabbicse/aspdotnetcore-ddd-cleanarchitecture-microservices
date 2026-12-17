package smtp

import (
	"bytes"
	"encoding/base64"
	"errors"
	"fmt"
	"io"
	"mime"
	"mime/multipart"
	"mime/quotedprintable"
	"net/mail"
	"net/textproto"
	"strings"
)

// maxParts stops a hostile message from nesting multiparts without end.
const maxParts = 100

// Parsed is what the sandbox keeps of a MIME message: the subject and the first text and HTML bodies.
// Attachments are dropped.
type Parsed struct {
	From    string
	Subject string
	Text    string
	HTML    string
}

// Parse decodes a raw RFC 5322 message: RFC 2047 encoded subjects, multipart/alternative and multipart/mixed (nested),
// base64 and quoted-printable bodies, and UTF-8, US-ASCII or ISO-8859-1 charsets.
func Parse(raw []byte) (Parsed, error) {
	msg, err := mail.ReadMessage(bytes.NewReader(raw))
	if err != nil {
		return Parsed{}, fmt.Errorf("reading message: %w", err)
	}

	dec := mime.WordDecoder{CharsetReader: charsetReader}
	subject, err := dec.DecodeHeader(msg.Header.Get("Subject"))
	if err != nil {
		subject = msg.Header.Get("Subject")
	}
	from, err := dec.DecodeHeader(msg.Header.Get("From"))
	if err != nil {
		from = msg.Header.Get("From")
	}

	p := Parsed{From: from, Subject: subject}
	parts := 0
	if err := walk(textproto.MIMEHeader(msg.Header), msg.Body, &p, &parts); err != nil {
		return Parsed{}, err
	}
	return p, nil
}

func walk(header textproto.MIMEHeader, body io.Reader, p *Parsed, parts *int) error {
	*parts++
	if *parts > maxParts {
		return errors.New("too many MIME parts")
	}

	contentType := header.Get("Content-Type")
	if contentType == "" {
		contentType = "text/plain; charset=us-ascii"
	}
	mediaType, params, err := mime.ParseMediaType(contentType)
	if err != nil {
		// A broken Content-Type: treat the body as plain text rather than lose the message.
		mediaType, params = "text/plain", map[string]string{}
	}

	if strings.HasPrefix(mediaType, "multipart/") {
		boundary := params["boundary"]
		if boundary == "" {
			return errors.New("multipart message without a boundary")
		}
		reader := multipart.NewReader(body, boundary)
		for {
			// NextRawPart leaves Content-Transfer-Encoding to us, so every part is decoded the same way.
			part, err := reader.NextRawPart()
			if errors.Is(err, io.EOF) {
				return nil
			}
			if err != nil {
				return fmt.Errorf("reading multipart: %w", err)
			}
			if err := walk(part.Header, part, p, parts); err != nil {
				return err
			}
		}
	}

	if disposition, _, _ := mime.ParseMediaType(header.Get("Content-Disposition")); disposition == "attachment" {
		return nil
	}
	if mediaType != "text/plain" && mediaType != "text/html" {
		return nil
	}
	if (mediaType == "text/plain" && p.Text != "") || (mediaType == "text/html" && p.HTML != "") {
		return nil // keep the first of each
	}

	decoded, err := io.ReadAll(transferDecoder(header.Get("Content-Transfer-Encoding"), body))
	if err != nil {
		return fmt.Errorf("decoding %s body: %w", mediaType, err)
	}
	text := toUTF8(decoded, params["charset"])
	if mediaType == "text/plain" {
		p.Text = text
	} else {
		p.HTML = text
	}
	return nil
}

func transferDecoder(encoding string, body io.Reader) io.Reader {
	switch strings.ToLower(strings.TrimSpace(encoding)) {
	case "base64":
		return base64.NewDecoder(base64.StdEncoding, newlineStripper{body})
	case "quoted-printable":
		return quotedprintable.NewReader(body)
	default:
		return body
	}
}

// newlineStripper drops CR and LF so base64 split over lines decodes.
type newlineStripper struct{ r io.Reader }

func (n newlineStripper) Read(p []byte) (int, error) {
	for {
		read, err := n.r.Read(p)
		kept := 0
		for _, b := range p[:read] {
			if b != '\r' && b != '\n' {
				p[kept] = b
				kept++
			}
		}
		if kept > 0 || err != nil {
			return kept, err
		}
	}
}

func toUTF8(b []byte, charset string) string {
	switch strings.ToLower(strings.TrimSpace(charset)) {
	case "iso-8859-1", "latin1", "windows-1252":
		runes := make([]rune, len(b))
		for i, c := range b {
			runes[i] = rune(c)
		}
		return string(runes)
	default: // utf-8, us-ascii and anything unknown are kept as they are
		return string(b)
	}
}

func charsetReader(charset string, input io.Reader) (io.Reader, error) {
	b, err := io.ReadAll(input)
	if err != nil {
		return nil, err
	}
	return strings.NewReader(toUTF8(b, charset)), nil
}
