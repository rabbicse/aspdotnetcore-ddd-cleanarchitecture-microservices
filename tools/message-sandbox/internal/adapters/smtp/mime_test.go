package smtp_test

import (
	"strings"
	"testing"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/smtp"
)

func crlf(s string) []byte { return []byte(strings.ReplaceAll(s, "\n", "\r\n")) }

func TestParseAlternativeWithQuotedPrintableAndBase64(t *testing.T) {
	raw := crlf(`From: Wallet <no-reply@wallet.example>
To: customer-1@wallet.example
Subject: =?utf-8?B?V2VsY29tZSB0byB5b3VyIHdhbGxldCDinJM=?=
MIME-Version: 1.0
Content-Type: multipart/alternative; boundary="b1"

--b1
Content-Type: text/plain; charset=utf-8
Content-Transfer-Encoding: quoted-printable

Amount: BDT 1,250.00 =E2=9C=93 and a long line that is soft-wrapped by the en=
coder.
--b1
Content-Type: text/html; charset=utf-8
Content-Transfer-Encoding: base64

PHA+QW1vdW50OiA8Yj5CRFQgMSwy
NTAuMDA8L2I+PC9wPg==
--b1--
`)
	p, err := smtp.Parse(raw)
	if err != nil {
		t.Fatal(err)
	}
	if p.Subject != "Welcome to your wallet ✓" {
		t.Errorf("subject = %q", p.Subject)
	}
	if p.From != "Wallet <no-reply@wallet.example>" {
		t.Errorf("from = %q", p.From)
	}
	if !strings.Contains(p.Text, "BDT 1,250.00 ✓") || !strings.Contains(p.Text, "encoder.") {
		t.Errorf("text = %q", p.Text)
	}
	if p.HTML != "<p>Amount: <b>BDT 1,250.00</b></p>" {
		t.Errorf("html = %q", p.HTML)
	}
}

func TestParseNestedMixedSkipsAttachments(t *testing.T) {
	raw := crlf(`Subject: Statement
Content-Type: multipart/mixed; boundary=outer

--outer
Content-Type: multipart/alternative; boundary=inner

--inner
Content-Type: text/plain

plain body
--inner
Content-Type: text/html

<p>html body</p>
--inner--
--outer
Content-Type: text/plain
Content-Disposition: attachment; filename="note.txt"

attached text
--outer--
`)
	p, err := smtp.Parse(raw)
	if err != nil {
		t.Fatal(err)
	}
	if strings.TrimSpace(p.Text) != "plain body" || strings.TrimSpace(p.HTML) != "<p>html body</p>" {
		t.Fatalf("parsed = %+v", p)
	}
}

func TestParseWithoutContentTypeIsPlainText(t *testing.T) {
	p, err := smtp.Parse(crlf("Subject: hi\n\nhello there\n"))
	if err != nil {
		t.Fatal(err)
	}
	if strings.TrimSpace(p.Text) != "hello there" || p.HTML != "" {
		t.Fatalf("parsed = %+v", p)
	}
}

func TestParseLatin1(t *testing.T) {
	raw := append(crlf("Subject: =?iso-8859-1?Q?caf=E9?=\nContent-Type: text/plain; charset=iso-8859-1\n\n"), 'c', 'a', 'f', 0xe9)
	p, err := smtp.Parse(raw)
	if err != nil {
		t.Fatal(err)
	}
	if p.Subject != "café" || p.Text != "café" {
		t.Fatalf("parsed = %+v", p)
	}
}

func TestParseRejectsMultipartWithoutBoundary(t *testing.T) {
	if _, err := smtp.Parse(crlf("Content-Type: multipart/alternative\n\nx\n")); err == nil {
		t.Fatal("expected an error")
	}
}
