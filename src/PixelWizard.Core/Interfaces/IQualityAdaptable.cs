using PixelWizard.Core.Media;

namespace PixelWizard.Core.Interfaces
{
    /// <summary>
    /// Optional capability of an <see cref="IHostVideoPipeline"/>: take a new <see cref="QualityRung"/> while running.
    /// Adapting quality only changes what is sent; it never starts, stops or pauses the session.
    /// </summary>
    public interface IQualityAdaptable
    {
        /// <summary>
        /// Requests the rung's bitrate, frame rate and resolution scale. Thread-safe and non-blocking: the pipeline
        /// thread applies it before its next frame, re-opening the encoder (which then opens with an IDR) when needed.
        /// </summary>
        void Apply(QualityRung rung);
    }
}
