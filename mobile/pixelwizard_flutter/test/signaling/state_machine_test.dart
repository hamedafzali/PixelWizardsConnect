import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';

final Matcher _illegal = throwsA(isA<IllegalSignalTransition>());

SignalStateMachine _pairedHost() => SignalStateMachine()
  ..onSend(const SignalRegister())
  ..onReceive(const SignalRegistered(code: 'K7Q2MX', resumeToken: 't'))
  ..onReceive(const SignalPeerJoined(rejoinToken: 'r'));

SignalStateMachine _pairedViewer() => SignalStateMachine()
  ..onSend(const SignalJoin('K7Q2MX'))
  ..onReceive(const SignalJoined(rejoinToken: 'r'));

void main() {
  group('host flow', () {
    test('register -> registered -> peer-joined', () {
      final m = SignalStateMachine();
      expect(m.onSend(const SignalRegister()), SignalState.registering);
      expect(m.role, SignalRole.host);
      expect(m.onReceive(const SignalRegistered(code: 'K7Q2MX', resumeToken: 't')),
          SignalState.waitingForPeer);
      expect(m.onReceive(const SignalPeerJoined()), SignalState.paired);
    });

    test('resume within the window', () {
      final m = SignalStateMachine()
        ..onSend(const SignalRegister())
        ..onReceive(const SignalRegistered(code: 'K7Q2MX', resumeToken: 't'));
      expect(m.onSocketLost(), SignalState.resumePending);
      expect(m.onSend(const SignalResume('t')), SignalState.resuming);
      expect(m.onReceive(const SignalResumed('K7Q2MX')), SignalState.waitingForPeer);
    });

    test('host offers, viewer answers; not the reverse', () {
      final h = _pairedHost();
      expect(() => h.onSend(const SignalAnswer('x')), _illegal);
      expect(() => h.onReceive(const SignalOffer('x')), _illegal);
      h.onSend(const SignalOffer('x'));
      h.onReceive(const SignalAnswer('y'));
      final v = _pairedViewer();
      expect(() => v.onSend(const SignalOffer('x')), _illegal);
      v.onReceive(const SignalOffer('x'));
      v.onSend(const SignalAnswer('y'));
    });
  });

  group('viewer flow', () {
    test('join -> joined', () {
      final m = SignalStateMachine();
      expect(m.onSend(const SignalJoin('K7Q2MX')), SignalState.joining);
      expect(m.role, SignalRole.viewer);
      expect(m.onReceive(const SignalJoined()), SignalState.paired);
    });

    test('a failed join ends the session', () {
      final m = SignalStateMachine()..onSend(const SignalJoin('K7Q2MX'));
      expect(m.onReceive(const SignalError(code: SignalErrorCode.codeUnknown)),
          SignalState.ended);
    });
  });

  group('illegal transitions are rejected', () {
    test('relay before pairing', () {
      final m = SignalStateMachine()
        ..onSend(const SignalRegister())
        ..onReceive(const SignalRegistered(code: 'K7Q2MX', resumeToken: 't'));
      expect(() => m.onSend(const SignalOffer('x')), _illegal);
      expect(() => m.onSend(const SignalEndOfCandidates()), _illegal);
      expect(() => m.onReceive(const SignalAnswer('x')), _illegal);
    });

    test('a second first-message', () {
      final m = _pairedHost();
      expect(() => m.onSend(const SignalRegister()), _illegal);
      expect(() => m.onSend(const SignalJoin('K7Q2MX')), _illegal);
      expect(() => m.onSend(const SignalRejoin('r')), _illegal);
      expect(() => m.onSend(const SignalResume('t')), _illegal);
    });

    test('router-only messages cannot be sent, client-only cannot be received', () {
      final m = SignalStateMachine();
      expect(() => m.onSend(const SignalRegistered(code: 'A', resumeToken: 't')), _illegal);
      expect(() => m.onSend(const SignalPeerJoined()), _illegal);
      expect(() => m.onReceive(const SignalRegister()), _illegal);
      expect(() => m.onReceive(const SignalJoin('K7Q2MX')), _illegal);
    });

    test('registered in the wrong state', () {
      final m = _pairedHost();
      expect(() => m.onReceive(const SignalRegistered(code: 'A', resumeToken: 't')), _illegal);
      expect(() => m.onReceive(const SignalJoined()), _illegal);
    });

    test('nothing is legal after ended', () {
      final m = _pairedHost()..onReceive(const SignalPeerLeft());
      expect(m.state, SignalState.ended);
      expect(() => m.onSend(const SignalOffer('x')), _illegal);
      expect(() => m.onSend(const SignalBye()), _illegal);
      expect(() => m.onReceive(const SignalError(code: 'x')), _illegal);
      expect(m.onSocketLost(), SignalState.ended);
    });

    test('error while idle is illegal', () {
      expect(() => SignalStateMachine().onReceive(const SignalError(code: 'x')), _illegal);
    });

    test('bye before pairing as a viewer is illegal', () {
      final m = SignalStateMachine()..onSend(const SignalJoin('K7Q2MX'));
      expect(() => m.onSend(const SignalBye()), _illegal);
    });
  });

  group('rejoin (phase 7)', () {
    test('paired -> socket lost -> rejoin -> rejoined(peerPresent)', () {
      final m = _pairedViewer();
      expect(m.onSocketLost(), SignalState.rejoinPending);
      expect(m.onSend(const SignalRejoin('r')), SignalState.rejoining);
      expect(m.onReceive(const SignalRejoined(rejoinToken: 'r2', peerPresent: true)),
          SignalState.paired);
    });

    test('peerPresent false waits for peer-rejoined', () {
      final m = _pairedHost()..onSocketLost();
      m.onSend(const SignalRejoin('r'));
      expect(m.onReceive(const SignalRejoined(rejoinToken: 'r2', peerPresent: false)),
          SignalState.peerDropped);
      expect(() => m.onSend(const SignalOffer('x')), _illegal);
      expect(m.onReceive(const SignalPeerRejoined()), SignalState.paired);
    });

    test('peer-dropped then peer-rejoined', () {
      final m = _pairedHost();
      expect(m.onReceive(const SignalPeerDropped()), SignalState.peerDropped);
      expect(m.onReceive(const SignalPeerRejoined()), SignalState.paired);
    });

    test('peer-rejoined is only valid after peer-dropped', () {
      expect(() => _pairedHost().onReceive(const SignalPeerRejoined()), _illegal);
    });

    test('rejoin-rejected ends the session', () {
      final m = _pairedViewer()..onSocketLost();
      m.onSend(const SignalRejoin('r'));
      expect(m.onReceive(const SignalError(code: SignalErrorCode.rejoinRejected)),
          SignalState.ended);
    });

    test('socket lost while still rejoining is final', () {
      final m = _pairedViewer()..onSocketLost();
      m.onSend(const SignalRejoin('r'));
      expect(m.onSocketLost(), SignalState.ended);
    });

    test('peer-dropped while peer already dropped is illegal', () {
      final m = _pairedHost()..onReceive(const SignalPeerDropped());
      expect(() => m.onReceive(const SignalPeerDropped()), _illegal);
    });
  });

  group('ending', () {
    test('bye from paired, host waiting and dropped peer', () {
      expect(_pairedHost().onSend(const SignalBye()), SignalState.ended);
      final waiting = SignalStateMachine()
        ..onSend(const SignalRegister())
        ..onReceive(const SignalRegistered(code: 'K7Q2MX', resumeToken: 't'));
      expect(waiting.onSend(const SignalBye()), SignalState.ended);
      final dropped = _pairedHost()..onReceive(const SignalPeerDropped());
      expect(dropped.onSend(const SignalBye()), SignalState.ended);
    });

    test('received bye and peer-left end the session', () {
      expect(_pairedViewer().onReceive(const SignalBye()), SignalState.ended);
      expect(_pairedViewer().onReceive(const SignalPeerLeft()), SignalState.ended);
    });

    test('socket loss before a reply fails the session', () {
      final m = SignalStateMachine()..onSend(const SignalRegister());
      expect(m.onSocketLost(), SignalState.ended);
    });
  });
}
