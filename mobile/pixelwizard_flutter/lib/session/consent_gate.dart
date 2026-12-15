/// Fail-closed consent (mirrors the .NET ConsentGate). Pure Dart.
library;

import 'dart:async';

/// Asks the person whether this connection may proceed. Anything other than an
/// explicit `true` is a denial.
typedef ConsentDecider = Future<bool?> Function();

/// The consent decision for one transport connection.
///
/// Safety rules:
/// * The default is Deny. A null decider, a null answer, a thrown error and a
///   timeout all mean Deny.
/// * There is deliberately no remember, auto-approve or "always allow" API.
/// * A decision belongs to one transport. A new connection, reconnect or rejoin
///   must call [decide] again; nothing here caches an earlier answer.
final class ConsentGate {
  ConsentGate({
    this.decider,
    this.timeout = const Duration(seconds: 30),
  });

  /// Null means nothing can approve, so the answer is always Deny.
  final ConsentDecider? decider;

  /// How long the person has to answer before the answer becomes Deny.
  final Duration timeout;

  /// Returns true only when the decider answered `true` within [timeout].
  Future<bool> decide() async {
    final ask = decider;
    if (ask == null) return false;
    final result = Completer<bool>();
    final timer = Timer(timeout, () {
      if (!result.isCompleted) result.complete(false);
    });
    unawaited(Future<bool?>.sync(ask).then<void>((answer) {
      if (!result.isCompleted) result.complete(answer ?? false);
    }, onError: (Object _) {
      if (!result.isCompleted) result.complete(false);
    }));
    final decision = await result.future;
    timer.cancel();
    return decision;
  }
}
