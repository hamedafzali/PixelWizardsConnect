package main

import (
	"fmt"
	"testing"
	"time"

	"github.com/coder/websocket"
)

// Mid-session recovery (P7.2): a dropped socket in a paired room keeps the room for the rejoin
// window, and a new socket with the side's rejoin token reattaches.

const bogusRejoinToken = "00000000000000000000000000000000000000000000000000000000000000ff"

func rejoinMsg(token string) string {
	return fmt.Sprintf(`{"v":1,"type":"rejoin","rejoinToken":%q}`, token)
}

// pairWithTokens pairs a host and a viewer and returns the rejoin token each was issued.
func pairWithTokens(t *testing.T, url string) (host, viewer *sigClient, code, hostTok, viewerTok string) {
	t.Helper()
	host = dialSignal(t, url)
	code, _ = host.register(t)
	viewer = dialSignal(t, url)
	viewer.send(t, fmt.Sprintf(`{"v":1,"type":"join","code":%q}`, code))
	j := viewer.recvType(t, "joined")
	pj := host.recvType(t, "peer-joined")
	viewerTok, _ = j["rejoinToken"].(string)
	hostTok, _ = pj["rejoinToken"].(string)
	if len(viewerTok) != 64 || len(hostTok) != 64 || viewerTok == hostTok {
		t.Fatalf("pairing should issue two distinct 32-byte hex tokens, got %q %q", hostTok, viewerTok)
	}
	return
}

func sideGone(code string, side string) bool {
	signalMu.Lock()
	defer signalMu.Unlock()
	r := signalRooms[code]
	if r == nil {
		return false
	}
	if side == "host" {
		return r.host == nil
	}
	return r.viewer == nil
}

func TestSignalRejoin_ViewerRejoinsWithinWindow(t *testing.T) {
	fc := newFakeClock()
	url := startSignalServer(t, func() { nowFunc = fc.Now })
	host, viewer, code, _, viewerTok := pairWithTokens(t, url)

	viewer.c.CloseNow()
	host.recvType(t, "peer-dropped")
	waitFor(t, "viewer drop", func() bool { return sideGone(code, "viewer") })
	fc.Advance(signalRejoinWindow - time.Second)

	v2 := dialSignal(t, url)
	v2.send(t, rejoinMsg(viewerTok))
	r := v2.recvType(t, "rejoined")
	next, _ := r["rejoinToken"].(string)
	if len(next) != 64 || next == viewerTok {
		t.Fatalf("rejoined should carry a fresh token, got %q", next)
	}
	// The host never dropped, so it is attached: nothing more to wait for.
	if pp, ok := r["peerPresent"].(bool); !ok || !pp {
		t.Fatalf("peerPresent should be true, got %v", r["peerPresent"])
	}
	host.recvType(t, "peer-rejoined")

	// The ICE restart signalling flows over the new socket, both ways, unaltered.
	offer := `{"v":1,"type":"offer","sdp":"restart"}`
	host.send(t, offer)
	if got, _ := v2.recvRawE(); string(got) != offer {
		t.Fatalf("viewer should get the offer unaltered, got %q", got)
	}
	answer := `{"v":1,"type":"answer","sdp":"ok"}`
	v2.send(t, answer)
	if got, _ := host.recvRawE(); string(got) != answer {
		t.Fatalf("host should get the answer unaltered, got %q", got)
	}
}

func TestSignalRejoin_PeerPresentFalseWhenBothDropped(t *testing.T) {
	url := startSignalServer(t)
	host, viewer, code, hostTok, _ := pairWithTokens(t, url)

	viewer.c.CloseNow()
	host.recvType(t, "peer-dropped")
	waitFor(t, "viewer drop", func() bool { return sideGone(code, "viewer") })
	host.c.CloseNow()
	waitFor(t, "host drop", func() bool { return sideGone(code, "host") })

	h2 := dialSignal(t, url)
	h2.send(t, rejoinMsg(hostTok))
	r := h2.recvType(t, "rejoined")
	if pp, ok := r["peerPresent"].(bool); !ok || pp {
		t.Fatalf("peerPresent must be an explicit false, got %v", r["peerPresent"])
	}
}

func TestSignalRejoin_HostRejoinsAndTokenIsSingleUse(t *testing.T) {
	url := startSignalServer(t)
	host, viewer, code, hostTok, _ := pairWithTokens(t, url)

	host.c.CloseNow()
	viewer.recvType(t, "peer-dropped")
	waitFor(t, "host drop", func() bool { return sideGone(code, "host") })

	h2 := dialSignal(t, url)
	h2.send(t, rejoinMsg(hostTok))
	h2.recvType(t, "rejoined")
	viewer.recvType(t, "peer-rejoined")

	// The used token is spent: it cannot attach a third socket.
	h3 := dialSignal(t, url)
	h3.send(t, rejoinMsg(hostTok))
	h3.expectError(t, "rejoin-rejected")
}

func TestSignalRejoin_RejectedAfterWindowAndRoomDeleted(t *testing.T) {
	fc := newFakeClock()
	url := startSignalServer(t, func() { nowFunc = fc.Now })
	host, viewer, code, _, viewerTok := pairWithTokens(t, url)

	viewer.c.CloseNow()
	host.recvType(t, "peer-dropped")
	waitFor(t, "viewer drop", func() bool { return sideGone(code, "viewer") })
	fc.Advance(signalRejoinWindow + time.Second)

	late := dialSignal(t, url)
	late.send(t, rejoinMsg(viewerTok))
	late.expectError(t, "rejoin-rejected")

	// Expiry deletes the room and the code is gone.
	sweepSignalRooms(fc.Now())
	if e, _ := roomState(code); e {
		t.Fatal("the room should be deleted when the window expires")
	}
	again := dialSignal(t, url)
	again.send(t, fmt.Sprintf(`{"v":1,"type":"join","code":%q}`, code))
	again.expectError(t, "code-unknown")
}

func TestSignalRejoin_WindowExpiresByItself(t *testing.T) {
	url := startSignalServer(t, func() { signalRejoinWindow = 150 * time.Millisecond })
	host, viewer, code, _, _ := pairWithTokens(t, url)
	viewer.c.CloseNow()
	host.recvType(t, "peer-dropped")
	host.recvType(t, "peer-left")
	host.expectClosed(t)
	waitFor(t, "room removal", func() bool { e, _ := roomState(code); return !e })
}

func TestSignalRejoin_WrongToken(t *testing.T) {
	url := startSignalServer(t)
	host, viewer, code, _, _ := pairWithTokens(t, url)
	viewer.c.CloseNow()
	host.recvType(t, "peer-dropped")
	waitFor(t, "viewer drop", func() bool { return sideGone(code, "viewer") })

	bad := dialSignal(t, url)
	bad.send(t, rejoinMsg(bogusRejoinToken))
	bad.expectError(t, "rejoin-rejected")

	// Not even the resume token of the same room works.
	signalMu.Lock()
	resume := signalRooms[code].token
	signalMu.Unlock()
	bad2 := dialSignal(t, url)
	bad2.send(t, rejoinMsg(resume))
	bad2.expectError(t, "rejoin-rejected")

	badShape := dialSignal(t, url)
	badShape.send(t, `{"v":1,"type":"rejoin"}`)
	badShape.expectError(t, "bad-message")
}

func TestSignalRejoin_TokenIsBoundToItsSide(t *testing.T) {
	url := startSignalServer(t)
	host, viewer, code, hostTok, _ := pairWithTokens(t, url)

	// The host's token only ever attaches as the host. The viewer side stays the original
	// viewer, and a different peer is never paired.
	host.c.CloseNow()
	viewer.recvType(t, "peer-dropped")
	waitFor(t, "host drop", func() bool { return sideGone(code, "host") })
	h2 := dialSignal(t, url)
	h2.send(t, rejoinMsg(hostTok))
	h2.recvType(t, "rejoined")
	viewer.recvType(t, "peer-rejoined")
	signalMu.Lock()
	room := signalRooms[code]
	ok := room.host != nil && room.viewer != nil && room.host.role == "host"
	signalMu.Unlock()
	if !ok {
		t.Fatal("the host token should reattach the host and leave the viewer attached")
	}
	// What the rejoined host sends reaches the viewer, not the host itself.
	h2.send(t, `{"v":1,"type":"end-of-candidates"}`)
	viewer.recvType(t, "end-of-candidates")
}

func TestSignalRejoin_OtherRoomsTokenDoesNotWork(t *testing.T) {
	url := startSignalServer(t)
	hostA, viewerA, codeA, _, _ := pairWithTokens(t, url)
	_, _, codeB, _, viewerBTok := pairWithTokens(t, url)

	viewerA.c.CloseNow()
	hostA.recvType(t, "peer-dropped")
	waitFor(t, "viewer drop", func() bool { return sideGone(codeA, "viewer") })

	// Room B's viewer token takes over room B's own viewer slot (it is the same peer), and
	// never room A's.
	other := dialSignal(t, url)
	other.send(t, rejoinMsg(viewerBTok))
	other.recvType(t, "rejoined")
	if !sideGone(codeA, "viewer") {
		t.Fatal("another room's token must never attach to this room")
	}
	signalMu.Lock()
	inB := signalRooms[codeB].viewer != nil && signalRooms[codeB].viewer.room == signalRooms[codeB]
	signalMu.Unlock()
	if !inB {
		t.Fatal("the token should have stayed within its own room")
	}
}

func TestSignalRejoin_RateLimitedLikeResume(t *testing.T) {
	url := startSignalServer(t, func() { rateLimitMax = 3 })
	host := dialSignal(t, url)
	code, _ := host.register(t) // first use of the limiter shared with resume
	viewer := dialSignal(t, url)
	viewer.send(t, fmt.Sprintf(`{"v":1,"type":"join","code":%q}`, code))
	viewer.recvType(t, "joined")
	host.recvType(t, "peer-joined")

	for i := 0; i < 2; i++ {
		c := dialSignal(t, url)
		c.send(t, rejoinMsg(bogusRejoinToken))
		c.expectError(t, "rejoin-rejected")
	}
	over := dialSignal(t, url)
	over.send(t, rejoinMsg(bogusRejoinToken))
	over.expectError(t, "rate-limited")
}

func TestSignalRejoin_CleanCloseAndByeStillEndTheRoom(t *testing.T) {
	url := startSignalServer(t)
	host, viewer, code, _, _ := pairWithTokens(t, url)
	viewer.c.Close(websocket.StatusNormalClosure, "")
	host.recvType(t, "peer-left")
	waitFor(t, "room removal", func() bool { e, _ := roomState(code); return !e })

	host2, viewer2, code2, _, _ := pairWithTokens(t, url)
	host2.send(t, `{"v":1,"type":"bye"}`)
	viewer2.recvType(t, "bye")
	viewer2.recvType(t, "peer-left")
	waitFor(t, "room removal", func() bool { e, _ := roomState(code2); return !e })
}

func TestSignalRejoin_RejoinNeverCreatesARoom(t *testing.T) {
	url := startSignalServer(t)
	c := dialSignal(t, url)
	c.send(t, rejoinMsg(bogusRejoinToken))
	c.expectError(t, "rejoin-rejected")
	signalMu.Lock()
	n := len(signalRooms)
	signalMu.Unlock()
	if n != 0 {
		t.Fatalf("rejoin must not create rooms, found %d", n)
	}
}
