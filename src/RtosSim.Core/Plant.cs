namespace RtosSim.Core;

public readonly record struct PlantPoint(double TimeMs, double Reference, double Value, double Command);

/// <summary>
/// OS の動きが制御にどう響くかを見るための、ごく簡単な制御対象。
/// Controller 役のタスクが「仕事を始めた時刻」にセンサーを読み、「終えた時刻」にモーター/サーボへ出力する。
/// その間に横取りや待ちがあれば入出力の遅れが伸び、遅れが大きいと振動・発散する。
/// </summary>
public abstract class Plant
{
    protected const double Dt = 0.0001; // 積分刻み 100µs
    double _t;
    double _nextRecord;
    double _sampledMeasurement;
    double _sampledDerivative;
    bool _hasSample;
    readonly List<PlantPoint> _history = new();
    readonly List<double> _latencies = new();
    double _sumSqErr;
    long _errCount;

    public IReadOnlyList<PlantPoint> History => _history;
    public IReadOnlyList<double> LatenciesUs => _latencies;
    public abstract string Name { get; }
    public abstract string Unit { get; }
    /// <summary>この値を超えたら「失敗」(墜落・コースアウト)。</summary>
    public abstract double FailLimit { get; }
    /// <summary>目標を切り替えた直後(SettleSec の間)を除いた、外乱・遅れによる最大のずれ。</summary>
    public double MaxAbsError { get; private set; }
    /// <summary>目標の切替直後は追従中なので最大誤差の集計から外す時間。</summary>
    protected abstract double SettleSec { get; }
    double _lastRef;
    double _settleUntil;
    public double RmsError => _errCount == 0 ? 0 : Math.Sqrt(_sumSqErr / _errCount);
    public double? FailedAtMs { get; private set; }
    public long Updates { get; private set; }
    double _sampleTime;

    protected abstract double Reference(double t);
    protected abstract double Measurement { get; }
    protected abstract double MeasurementRate { get; }
    protected abstract double CommandOutput { get; }
    protected abstract void Step(double t, double dt);
    protected abstract void ApplyControl(double reference, double measured, double measuredRate);
    protected abstract void ResetState();

    public void Reset()
    {
        _t = 0; _nextRecord = 0; _hasSample = false;
        _history.Clear(); _latencies.Clear();
        _sumSqErr = 0; _errCount = 0; MaxAbsError = 0; FailedAtMs = null; Updates = 0;
        _lastRef = 0; _settleUntil = 0;
        ResetState();
    }

    public void AdvanceTo(double tSec)
    {
        while (_t + Dt <= tSec + 1e-12)
        {
            if (FailedAtMs is null) Step(_t, Dt);
            _t += Dt;
            var reference = Reference(_t);
            if (reference != _lastRef) { _lastRef = reference; _settleUntil = _t + SettleSec; }
            var err = Measurement - reference;
            if (FailedAtMs is null)
            {
                _sumSqErr += err * err; _errCount++;
                if (_t >= _settleUntil) MaxAbsError = Math.Max(MaxAbsError, Math.Abs(err));
                if (Math.Abs(err) > FailLimit) FailedAtMs = _t * 1000;
            }
            if (_t >= _nextRecord)
            {
                _history.Add(new PlantPoint(_t * 1000, Reference(_t), Measurement, CommandOutput));
                _nextRecord += 0.001;
            }
        }
    }

    /// <summary>Controller タスクが仕事を始めた(センサー値を読んだ)。</summary>
    public void OnSample(double tSec)
    {
        tSec = Math.Max(tSec, _t); // 過去の時刻は戻せないので、その時点の値で代用する
        AdvanceTo(tSec);
        _sampledMeasurement = Measurement;
        _sampledDerivative = MeasurementRate;
        _sampleTime = tSec;
        _hasSample = true;
    }

    /// <summary>Controller タスクが仕事を終えた(出力を書いた)。</summary>
    public void OnOutput(double tSec)
    {
        AdvanceTo(tSec);
        if (!_hasSample) return;
        _latencies.Add((tSec - _sampleTime) * 1e6);
        ApplyControl(Reference(_sampleTime), _sampledMeasurement, _sampledDerivative);
        _hasSample = false;
        Updates++;
    }

    public static Plant? Create(PlantKind kind) => kind switch
    {
        PlantKind.DroneRoll => new DroneRollPlant(),
        PlantKind.CarLateral => new CarLateralPlant(),
        _ => null,
    };
}

/// <summary>
/// ドローンのロール軸 1 本。θ'' = u_motor(+突風)、モーターは時定数 8ms の一次遅れ。
/// PD 制御(Kp=1264, Kd=63)は交差周波数 約60rad/s・位相余裕 約46° になるよう選んだ。
/// 位相余裕を時間に直すと「入出力遅れ 約13ms」までは持ちこたえる計算(理論値)。
/// </summary>
public sealed class DroneRollPlant : Plant
{
    const double Kp = 1264, Kd = 63, Tau = 0.008, UMax = 900;
    double _theta, _omega, _uCmd, _uMotor;
    public override string Name => "ドローン ロール角";
    public override string Unit => "deg";
    public override double FailLimit => 60 * Math.PI / 180;
    protected override double SettleSec => 0.15;

    protected override double Reference(double t) => t switch
    {
        < 0.2 => 0,
        < 0.9 => 0.3,
        < 1.5 => -0.3,
        _ => 0,
    };
    protected override double Measurement => _theta;
    protected override double MeasurementRate => _omega;
    protected override double CommandOutput => _uMotor;

    protected override void ResetState() { _theta = _omega = _uCmd = _uMotor = 0; }

    protected override void Step(double t, double dt)
    {
        var gust = t is >= 1.2 and < 1.25 ? 40.0 : 0.0; // 突風(角加速度 rad/s²)
        _uMotor += (_uCmd - _uMotor) * dt / Tau;
        var acc = _uMotor + gust;
        _omega += acc * dt;
        _theta += _omega * dt;
    }

    protected override void ApplyControl(double reference, double measured, double rate)
    {
        _uCmd = Math.Clamp(Kp * (reference - measured) - Kd * rate, -UMax, UMax);
    }

    public static double ToDisplay(double rad) => rad * 180 / Math.PI;
}

/// <summary>
/// ラジコンカー(ホイールベース 0.26m・8m/s)の車線変更。横ずれ y と向き ψ を自転車モデルで積分し、
/// サーボは時定数 40ms の一次遅れ・舵角 ±0.4rad。PD(Kp=0.205, Kd=0.0513)は交差 約12rad/s・位相余裕 約46°、
/// 遅れに直すと 約67ms までは持ちこたえる計算(理論値)。
/// </summary>
public sealed class CarLateralPlant : Plant
{
    const double V = 8.0, L = 0.26, Tau = 0.04, DeltaMax = 0.4, Kp = 0.205, Kd = 0.0513;
    double _y, _psi, _deltaCmd, _delta;
    public override string Name => "ラジコンカー 横ずれ";
    public override string Unit => "m";
    public override double FailLimit => 0.8;
    protected override double SettleSec => 0.5;

    protected override double Reference(double t) => t switch
    {
        < 0.3 => 0,
        < 1.1 => 0.5,
        _ => 0,
    };
    protected override double Measurement => _y;
    protected override double MeasurementRate => V * Math.Sin(_psi);
    protected override double CommandOutput => _delta;

    protected override void ResetState() { _y = _psi = _deltaCmd = _delta = 0; }

    protected override void Step(double t, double dt)
    {
        _delta += (_deltaCmd - _delta) * dt / Tau;
        var bump = t is >= 1.5 and < 1.53 ? 0.6 : 0.0; // 段差で向きが乱れる(rad/s)
        _psi += (V / L * Math.Tan(_delta) + bump) * dt;
        _y += V * Math.Sin(_psi) * dt;
    }

    protected override void ApplyControl(double reference, double measured, double rate)
    {
        _deltaCmd = Math.Clamp(Kp * (reference - measured) - Kd * rate, -DeltaMax, DeltaMax);
    }
}
