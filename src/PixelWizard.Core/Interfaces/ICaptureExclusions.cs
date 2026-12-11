using System;
using System.Collections.Generic;

namespace PixelWizard.Core.Interfaces
{
    /// <summary>
    /// The set of native windows (macOS CGWindowID / NSWindow windowNumber) that a screen capture must
    /// leave out of the video, so the host annotation overlay and the viewing badge are never burned
    /// into the stream. Windows register under an owner key and unregister when they close.
    /// </summary>
    public interface ICaptureExclusions
    {
        /// <summary>Registers (or replaces) the window number owned by <paramref name="owner"/>. Numbers of zero or less remove the owner's entry.</summary>
        void Register(object owner, long windowNumber);

        /// <summary>Removes whatever <paramref name="owner"/> registered.</summary>
        void Unregister(object owner);

        /// <summary>Snapshot of the distinct window numbers to exclude, ascending.</summary>
        IReadOnlyCollection<long> Snapshot();

        /// <summary>Increments on every change, so a capture can tell its cached filter is stale.</summary>
        int Version { get; }
    }

    /// <summary>Thread-safe <see cref="ICaptureExclusions"/>. <see cref="Shared"/> is the process-wide instance the host app and the capture both use.</summary>
    public sealed class CaptureExclusionRegistry : ICaptureExclusions
    {
        public static CaptureExclusionRegistry Shared { get; } = new();

        private readonly object _gate = new();
        private readonly Dictionary<object, long> _byOwner = new(ReferenceEqualityComparer.Instance);
        private int _version;

        public int Version { get { lock (_gate) return _version; } }

        public void Register(object owner, long windowNumber)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            lock (_gate)
            {
                if (windowNumber <= 0)
                {
                    if (_byOwner.Remove(owner)) _version++;
                    return;
                }
                if (_byOwner.TryGetValue(owner, out var existing) && existing == windowNumber) return;
                _byOwner[owner] = windowNumber;
                _version++;
            }
        }

        public void Unregister(object owner)
        {
            if (owner == null) return;
            lock (_gate)
            {
                if (_byOwner.Remove(owner)) _version++;
            }
        }

        public IReadOnlyCollection<long> Snapshot()
        {
            lock (_gate)
            {
                var set = new SortedSet<long>(_byOwner.Values);
                return new List<long>(set);
            }
        }
    }
}
