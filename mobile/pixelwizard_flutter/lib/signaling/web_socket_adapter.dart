import 'dart:async';

import 'package:web_socket_channel/web_socket_channel.dart';

import 'signaling_client.dart';

/// [SignalSocket] over `package:web_socket_channel`. Binary frames are dropped:
/// the router never sends them and the client has no use for them.
final class WebSocketSignalSocket implements SignalSocket {
  WebSocketSignalSocket._(this._channel)
      : frames =
            _channel.stream.where((Object? m) => m is String).cast<String>();

  final WebSocketChannel _channel;

  @override
  final Stream<String> frames;

  /// Connects and waits for the handshake. Throws if it fails.
  static Future<WebSocketSignalSocket> connect(Uri url) async {
    final channel = WebSocketChannel.connect(url);
    await channel.ready;
    return WebSocketSignalSocket._(channel);
  }

  @override
  void send(String text) => _channel.sink.add(text);

  @override
  Future<void> close() => _channel.sink.close();
}

/// A [SignalSocketConnector] for the real network.
Future<SignalSocket> connectWebSocket(Uri url) =>
    WebSocketSignalSocket.connect(url);
