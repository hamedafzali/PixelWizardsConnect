package main

import (
	"context"
	"net/http"
	"testing"
	"time"

	"github.com/coder/websocket"
)

func dialWithOrigin(url string, origin *string) (*websocket.Conn, *http.Response, error) {
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	opts := &websocket.DialOptions{}
	if origin != nil {
		opts.HTTPHeader = http.Header{"Origin": {*origin}}
	}
	return websocket.Dial(ctx, url, opts)
}

func TestSignal_OriginCheck(t *testing.T) {
	const allowed = "https://viewer.example.org"
	str := func(s string) *string { return &s }
	tests := []struct {
		name    string
		allowed string
		origin  *string
		ok      bool
	}{
		{"no origin", allowed, nil, true},
		{"no origin, empty list", "", nil, true},
		{"allowed origin", allowed, str(allowed), true},
		{"case differs", allowed, str("HTTPS://Viewer.Example.ORG"), true},
		{"explicit default port", allowed, str("https://viewer.example.org:443"), true},
		{"listed with default port", "https://viewer.example.org:443", str(allowed), true},
		{"http default port", "http://viewer.example.org", str("http://viewer.example.org:80"), true},
		{"second entry, whitespace", " https://a.example.org , " + allowed, str(allowed), true},
		{"disallowed origin", allowed, str("https://evil.example.com"), false},
		{"different scheme", allowed, str("http://viewer.example.org"), false},
		{"different port", allowed, str("https://viewer.example.org:8443"), false},
		{"null", allowed, str("null"), false},
		{"null, empty list", "", str("null"), false},
		{"empty list, any origin", "", str(allowed), false},
		{"garbage origin", allowed, str("not an origin"), false},
	}
	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			set, err := parseAllowedOrigins(tc.allowed)
			if err != nil {
				t.Fatal(err)
			}
			url := startSignalServer(t, func() { signalAllowedOrigins = set })
			c, resp, err := dialWithOrigin(url, tc.origin)
			if tc.ok {
				if err != nil {
					t.Fatalf("dial: %v", err)
				}
				c.CloseNow()
				return
			}
			if err == nil {
				c.CloseNow()
				t.Fatal("upgrade succeeded, want rejection")
			}
			if resp == nil || resp.StatusCode != http.StatusForbidden {
				t.Fatalf("response = %v, want 403", resp)
			}
			if n := openSockets(); n != 0 {
				t.Fatalf("open sockets = %d, want 0", n)
			}
			signalMu.Lock()
			rooms := len(signalRooms)
			signalMu.Unlock()
			if rooms != 0 {
				t.Fatalf("rooms = %d, want 0", rooms)
			}
		})
	}
}

func TestParseAllowedOrigins(t *testing.T) {
	good := []struct {
		in   string
		want []string
	}{
		{"", nil},
		{"  ", nil},
		{"https://viewer.example.org", []string{"https://viewer.example.org"}},
		{"https://viewer.example.org/", []string{"https://viewer.example.org"}},
		{" https://A.example.org:443 ,http://b.example.org:8080,, ",
			[]string{"https://a.example.org", "http://b.example.org:8080"}},
		{"http://[::1]:3000", []string{"http://[::1]:3000"}},
	}
	for _, tc := range good {
		got, err := parseAllowedOrigins(tc.in)
		if err != nil {
			t.Errorf("%q: unexpected error %v", tc.in, err)
			continue
		}
		if len(got) != len(tc.want) {
			t.Errorf("%q: got %v, want %v", tc.in, got, tc.want)
		}
		for _, w := range tc.want {
			if !got[w] {
				t.Errorf("%q: missing %q in %v", tc.in, w, got)
			}
		}
	}

	for _, in := range []string{
		"https://viewer.example.org/app",
		"https://viewer.example.org?x=1",
		"viewer.example.org",
		"//viewer.example.org",
		"ftp://viewer.example.org",
		"https://",
		"null",
		"*",
		"https://user@viewer.example.org",
		"https://ok.example.org,ftp://bad.example.org",
	} {
		if _, err := parseAllowedOrigins(in); err == nil {
			t.Errorf("%q: expected error", in)
		}
	}
}

func TestSignal_OriginRejectedDoesNotUseSocketSlot(t *testing.T) {
	url := startSignalServer(t, func() {
		signalAllowedOrigins = map[string]bool{"https://viewer.example.org": true}
		signalMaxSocketsPerIP = 1
	})
	bad := "https://evil.example.com"
	for i := 0; i < 3; i++ {
		if c, _, err := dialWithOrigin(url, &bad); err == nil {
			c.CloseNow()
			t.Fatal("bad origin accepted")
		}
	}
	c, _, err := dialWithOrigin(url, nil)
	if err != nil {
		t.Fatalf("dial after rejections: %v", err)
	}
	defer c.CloseNow()
}
