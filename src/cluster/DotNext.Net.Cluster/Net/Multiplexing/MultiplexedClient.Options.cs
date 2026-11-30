using static System.Threading.Timeout;

namespace DotNext.Net.Multiplexing;

partial class MultiplexedClient
{
    /// <summary>
    /// Represents multiplexing client options.
    /// </summary>
    public class Options : MultiplexingOptions
    {
        /// <summary>
        /// Gets or sets the send/receive timeout.
        /// </summary>
        public TimeSpan Timeout
        {
            get;
            init
            {
                Threading.Timeout.Validate(value);

                field = value;
            }
        } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Determines a drift between heartbeat packet and regular network timeout.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not in range (0..1).</exception>
        public double HeartbeatDrift
        {
            get;
            init => field = double.IsNormal(value) && value is > 0D and < 1D
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value));
        } = .5D;

        internal TimeSpan HeartbeatTimeout => Timeout == InfiniteTimeSpan
            ? InfiniteTimeSpan
            : Timeout * HeartbeatDrift;

        /// <summary>
        /// Gets or sets the delay before the first reconnection attempt after a failed connection attempt.
        /// </summary>
        /// <remarks>
        /// The delay doubles after every subsequent failed attempt until <see cref="ReconnectBackoffLimit"/> is reached.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not positive.</exception>
        public TimeSpan ReconnectDelay
        {
            get;
            init
            {
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);

                field = value;
            }
        } = TimeSpan.FromMilliseconds(50);

        /// <summary>
        /// Gets or sets the number of failed connection attempts required to reach the maximum reconnection delay.
        /// </summary>
        /// <remarks>
        /// The maximum delay is <see cref="ReconnectDelay"/> multiplied by 2 raised to the power of this value.
        /// Zero means that the delay is constant.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or greater than 30.</exception>
        public int ReconnectBackoffLimit
        {
            get;
            init
            {
                if ((uint)value > MaxReconnectBackoffLimit)
                    throw new ArgumentOutOfRangeException(nameof(value));

                field = value;
            }
        } = 7;

        private const int MaxReconnectBackoffLimit = 30;
    }
}