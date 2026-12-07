namespace WrenoneWatts.Helpers;

public class SmoothingHelper
{
    private double _previousValue;
    private bool _hasValue;

    public double Alpha { get; set; }

    public SmoothingHelper(double alpha = 0.3)
    {
        if (!double.IsFinite(alpha) || alpha is <= 0.0 or > 1.0)
            throw new ArgumentOutOfRangeException(nameof(alpha), "Alpha must be between (0.0, 1.0].");
        Alpha = alpha;
    }

    public double Smooth(double rawValue)
    {
        if (!double.IsFinite(rawValue))
            return _hasValue ? _previousValue : 0.0;

        if (!_hasValue)
        {
            _previousValue = rawValue;
            _hasValue = true;
            return rawValue;
        }

        double alpha = double.IsFinite(Alpha) ? Math.Clamp(Alpha, 1e-9, 1.0) : 0.3;
        double smoothed = (alpha * rawValue) + ((1.0 - alpha) * _previousValue);
        _previousValue = smoothed;
        return smoothed;
    }

    public void Reset()
    {
        _hasValue = false;
        _previousValue = 0.0;
    }

    /// <summary>
    /// Pure calculation static helper for testing or single-step evaluation.
    /// </summary>
    public static double CalculateEma(double currentRaw, double previousSmoothed, double alpha)
    {
        if (!double.IsFinite(currentRaw))
        {
            return double.IsFinite(previousSmoothed) ? previousSmoothed : 0.0;
        }
        if (!double.IsFinite(previousSmoothed))
        {
            previousSmoothed = currentRaw;
        }
        alpha = double.IsFinite(alpha) ? Math.Clamp(alpha, 0.01, 1.0) : 0.3;
        return (alpha * currentRaw) + ((1.0 - alpha) * previousSmoothed);
    }
}

/// <summary>
/// 1D Innovation-Gated Adaptive Kalman Filter (inspired by One-Euro &amp; Singer maneuver models).
/// Suppresses micro-jitter at steady state with tight measurement covariance while dynamically
/// expanding process covariance on true workload step-changes for near-zero transient lag.
/// </summary>
public sealed class AdaptiveKalmanSmoother
{
    private double _stateEstimate;
    private double _errorCovariance = 1.0;
    private bool _initialized;

    /// <summary>
    /// User responsiveness preference in (0, 1]. Higher values increase baseline process noise Q
    /// and lower measurement noise R, reacting faster.
    /// </summary>
    public double Responsiveness { get; set; }

    public double CurrentEstimate => _stateEstimate;

    public AdaptiveKalmanSmoother(double responsiveness = 0.3)
    {
        Responsiveness = double.IsFinite(responsiveness) ? Math.Clamp(responsiveness, 0.05, 1.0) : 0.3;
    }

    public double Filter(double measurement)
    {
        if (!double.IsFinite(measurement))
        {
            return _initialized ? _stateEstimate : 0.0;
        }

        if (!_initialized)
        {
            _stateEstimate = measurement;
            _errorCovariance = 1.0;
            _initialized = true;
            return measurement;
        }

        double resp = double.IsFinite(Responsiveness) ? Math.Clamp(Responsiveness, 0.05, 1.0) : 0.3;

        // Innovation (residual) between incoming hardware reading and prior state
        double innovation = measurement - _stateEstimate;
        double absInnovation = Math.Abs(innovation);
        double scale = Math.Max(1.0, Math.Abs(_stateEstimate));
        double normalizedInnovation = absInnovation / scale;

        // Base process variance Q and measurement noise variance R
        double baseQ = 0.02 + (0.60 * resp * resp);
        double measurementR = Math.Max(0.005, 1.2 * (1.0 - (0.85 * resp)));

        // Innovation-gated maneuver boost: if normalized step > 8%, quadratically open Kalman gain
        double maneuverBoost = normalizedInnovation > 0.08
            ? 1.0 + (28.0 * normalizedInnovation * normalizedInnovation)
            : 1.0;

        double predictedCovariance = _errorCovariance + (baseQ * maneuverBoost);
        double kalmanGain = predictedCovariance / (predictedCovariance + measurementR);

        _stateEstimate += kalmanGain * innovation;
        _errorCovariance = (1.0 - kalmanGain) * predictedCovariance;

        return _stateEstimate;
    }

    public void Reset()
    {
        _initialized = false;
        _stateEstimate = 0.0;
        _errorCovariance = 1.0;
    }
}
