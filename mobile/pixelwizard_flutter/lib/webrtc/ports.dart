/// Seams between the session logic and the WebRTC plugin. Everything the
/// controllers need from flutter_webrtc is one of these interfaces, so they run
/// against fakes with no device and no plugin channel.
library;

import 'dart:typed_data';

import 'package:flutter/widgets.dart';

/// One trickled ICE candidate (the same three fields signaling relays).
final class IceCandidateInit {
  const IceCandidateInit(this.candidate, {this.sdpMid, this.sdpMLineIndex});
  final String candidate;
  final String? sdpMid;
  final int? sdpMLineIndex;
}

enum SdpKind { offer, answer }

enum PeerState { connecting, connected, disconnected, failed, closed }

/// An ordered, reliable data channel carrying binary messages.
abstract interface class DataChannelPort {
  String get label;

  /// True once the channel is open and [send] works.
  bool get isOpen;

  /// Fires once when the channel opens (the adapter replays it if already open).
  Stream<void> get opened;

  /// Fires once when the channel closes.
  Stream<void> get closed;

  /// Binary messages received (text messages are dropped by the adapter).
  Stream<Uint8List> get messages;

  void send(Uint8List data);
  void close();
}

/// A video track produced locally (the camera). Opaque to the controllers.
abstract interface class LocalVideoTrack {}

/// A started camera: preview widget, track and the field controls.
abstract interface class CameraSession {
  /// The track to attach to the peer connection once media is allowed.
  LocalVideoTrack get track;

  /// A widget showing the local preview (never contains annotations).
  Widget buildPreview(BuildContext context);

  /// Width / height of the video, or null until known.
  double? get aspectRatio;

  /// True when the active camera has a torch.
  Future<bool> hasTorch();
  Future<void> setTorch({required bool on});
  Future<void> setZoom(double level);

  /// Switches front/rear. Returns true if the camera changed.
  Future<bool> switchCamera();

  /// Stops capture and releases the camera.
  Future<void> stop();
}

/// Opens the camera. Nothing here touches a peer connection.
abstract interface class CameraSource {
  /// Asks for permission without leaving the camera running. False when blocked.
  Future<bool> requestPermission();

  /// Starts capture (rear camera first).
  Future<CameraSession> start();
}

/// Video received from the other peer.
abstract interface class RemoteVideo {
  Widget build(BuildContext context);
  double? get aspectRatio;
  Future<void> dispose();
}

/// One WebRTC peer connection.
abstract interface class PeerPort {
  Stream<IceCandidateInit> get iceCandidates;

  /// Fires once when local candidate gathering completes.
  Stream<void> get gatheringComplete;
  Stream<PeerState> get state;

  /// Channels created by the remote side (the viewer receives these).
  Stream<DataChannelPort> get incomingChannels;

  /// Remote video once a track arrives (the viewer).
  Stream<RemoteVideo> get remoteVideo;

  /// Host: creates an ordered channel. Call before [createOffer].
  Future<DataChannelPort> createChannel(String label);

  /// Host: reserves a send-only video slot with NO track in it. Nothing is
  /// sent until [attachVideo]. (The viewer never calls this: its receive slot
  /// comes from the host's offer.)
  Future<void> addVideoSlot({required bool send});

  Future<String> createOffer();
  Future<String> createAnswer();
  Future<void> setLocalDescription(SdpKind kind, String sdp);
  Future<void> setRemoteDescription(SdpKind kind, String sdp);
  Future<void> addCandidate(IceCandidateInit candidate);

  /// Puts [track] into the video slot. Only the host controller calls this, and
  /// only while `HostSessionCore.mayStreamMedia` is true.
  Future<void> attachVideo(LocalVideoTrack track);

  /// Empties the video slot at once. Safe to call when nothing is attached.
  Future<void> detachVideo();

  /// True while a track sits in the video slot.
  bool get hasVideoAttached;

  Future<void> close();
}

/// Builds a peer with the given ICE servers (STUN/TURN from signaling).
typedef PeerFactory = Future<PeerPort> Function(
    List<Map<String, Object?>> iceServers);
