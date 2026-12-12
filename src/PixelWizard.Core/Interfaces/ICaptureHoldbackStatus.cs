using System;

namespace PixelWizard.Core.Interfaces
{
    /// <summary>
    /// Optional capability of a capture: it can report that it is withholding frames because an overlay or
    /// badge window that must stay out of the picture could not be excluded yet (fail closed). This only
    /// REPORTS the state; it never causes a frame to be produced.
    /// </summary>
    public interface ICaptureHoldbackStatus
    {
        /// <summary>True while frames are withheld because at least one exclusion window is unresolved.</summary>
        bool IsWithholdingFrames { get; }

        /// <summary>How many registered exclusion windows are unresolved right now (never their titles).</summary>
        int UnresolvedExclusionCount { get; }

        /// <summary>
        /// Raised only when <see cref="IsWithholdingFrames"/> changes (true when frames start being withheld,
        /// false when they resume). May be raised on the capture thread; handlers must not block.
        /// </summary>
        event Action<bool>? WithholdingChanged;
    }

    /// <summary>
    /// Pure, thread-safe transition tracker behind <see cref="ICaptureHoldbackStatus"/>. Feed it the current
    /// unresolved count on every check; it raises <see cref="WithholdingChanged"/> only on 0 to more-than-0
    /// and more-than-0 to 0 edges.
    /// </summary>
    public sealed class HoldbackTracker : ICaptureHoldbackStatus
    {
        private readonly object _gate = new();
        private int _unresolved;

        public bool IsWithholdingFrames { get { lock (_gate) return _unresolved > 0; } }

        public int UnresolvedExclusionCount { get { lock (_gate) return _unresolved; } }

        public event Action<bool>? WithholdingChanged;

        /// <summary>Records the current unresolved count (negative values count as zero).</summary>
        public void Update(int unresolvedCount)
        {
            if (unresolvedCount < 0) unresolvedCount = 0;
            bool? changedTo = null;
            lock (_gate)
            {
                bool was = _unresolved > 0;
                _unresolved = unresolvedCount;
                bool now = unresolvedCount > 0;
                if (was != now) changedTo = now;
            }
            if (changedTo is bool b)
            {
                try { WithholdingChanged?.Invoke(b); }
                catch { /* informational only: a failing listener must never affect capture */ }
            }
        }
    }
}
