using System.Globalization;
using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using RandN;
using RandN.Compat;

namespace KfChatDotNetBot.Services;

public static class Cecil
{
    public static double Consult(Skew skew, double minThreshold = 0)
    {
        var rand = RandomShim.Create(StandardRng.Create());
        var r = rand.NextDouble();
        if (r < skew.LossRate)
        {
            return 0;
        }

        var winRate = 1 - skew.LossRate;
        var scaledR = (r - skew.LossRate) / winRate;

        double baseResult;
        switch (skew)
        {
            case BetaSkew betaSkew:
                baseResult = Beta.InvCDF(betaSkew.Alpha, betaSkew.Beta, scaledR) * betaSkew.CalibratedMaxWin;
                break;
            case GammaSkew gammaSkew:
                baseResult = Gamma.InvCDF(gammaSkew.Weight, gammaSkew.B, scaledR);
                break;
            case KenoSkew k:
                return k.Pick(r);
            default:
                return 0;
        }

        baseResult /= winRate;
        
        if (minThreshold == 0) return baseResult;

        var limit = (skew is BetaSkew b) ? b.MaxWin : double.MaxValue;
        
        return Math.Min(Round(baseResult, minThreshold), limit);

        double Round(double baseR, double minT)
        {
            var lower = Math.Floor(baseR / minT) * minT;
            var upper = lower + minT;
            var roundChance = (baseR - lower) / minT;
            return (rand.NextDouble() < roundChance) ? upper : lower;
        }
        
    }
}

public abstract class Skew
{
    public double Weight;
    public double LossRate;
    protected double TargetEv = 1;
    public abstract void Calibrate(double winRate);

    public void Rig(double desiredEv, double lr)
    {
        TargetEv = desiredEv;
        Calibrate(1-lr);
    }

    /// <summary>
    /// Parses a serialized configuration token string from the HTML configuration utility
    /// and instantiates a fully calibrated Skew state profile.
    /// </summary>
    /// <param name="token">Example formats: "B:0.5:50:0:0.95" or "G:1.2:0.05:1.0"</param>
    public static Skew FromToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException("Engine initialization token cannot be empty.", nameof(token));

        string[] parts = token.Split(':');
        string typeId = parts[0].ToUpper(CultureInfo.InvariantCulture);

        switch (typeId)
        {
            case "B":
                if (parts.Length != 5)
                    throw new FormatException("BetaSkew token profile requires exactly 5 dynamic segments.");

                double bVol = double.Parse(parts[1], CultureInfo.InvariantCulture);
                double bMw = double.Parse(parts[2], CultureInfo.InvariantCulture);
                double bLr = double.Parse(parts[3], CultureInfo.InvariantCulture);
                double bEv = double.Parse(parts[4], CultureInfo.InvariantCulture);

                // Instantiates structural object components, automatically applying calibrated settings.
                BetaSkew beta = new BetaSkew(bVol, bMw, bLr);
                beta.Rig(bEv, bLr); 
                return beta;

            case "G":
                if (parts.Length != 4)
                    throw new FormatException("GammaSkew token profile requires exactly 4 dynamic segments.");

                double gWght = double.Parse(parts[1], CultureInfo.InvariantCulture);
                double gLr = double.Parse(parts[2], CultureInfo.InvariantCulture);
                double gEv = double.Parse(parts[3], CultureInfo.InvariantCulture);

                GammaSkew gamma = new GammaSkew(gWght, gLr);
                gamma.Rig(gEv, gLr);
                return gamma;

            default:
                throw new NotSupportedException($"Unrecognized skew mathematical distribution identifier classification: '{typeId}'");
        }
    }
}

public class BetaSkew : Skew
{
    public readonly double MaxWin;
    public double CalibratedMaxWin;
    public double Beta;
    public double Alpha;

    public BetaSkew(double vol, double mw, double lr)
    {
        MaxWin = mw;
        Weight = vol;
        LossRate = lr;
        Rig(1, lr);
    }

    public override void Calibrate(double winRate)
    {
        CalibratedMaxWin = MaxWin * winRate;
        var normalizer = TargetEv / CalibratedMaxWin;
        Alpha = normalizer * Weight;
        Beta = (1 - normalizer) * Weight;
    }
}

public class GammaSkew : Skew
{
    public double Alpha;
    public double B;

    public GammaSkew(double wght, double lr)
    {
        Weight = wght;
        LossRate = lr;
        Alpha = Math.Pow(Weight, Weight) / SpecialFunctions.Gamma(wght);
        Rig(1, lr);
    }

    public override void Calibrate(double winRate)
    {
        B = (Weight / TargetEv);// * winRate;
    }
}

public class KenoSkew : Skew
{
    private readonly double[] payouts; //essentially one row of the payout tables from keno
    private readonly double[] odds; //use kenopayouts 
    private readonly double[] calibrated;
    private readonly int floor;

    public KenoSkew(double[] p, double[] o)
    {
        payouts = p;
        odds = o;
        calibrated = new double[payouts.Length];
        floor = Array.IndexOf(payouts, payouts.Min());
        LossRate = 0; //not used for keno skews since 0x payouts are included in the payout table
        Rig(1, LossRate);
    }
    
        /// <summary>
    /// Fits a Beta or Gamma skew onto a payout table. Every value the skew could roll is split between the two
    /// nearest payouts in proportion to distance, which keeps the average the same. Rolls outside of the table
    /// go to its lowest/highest payout. Call Rig on the result to correct the RTP for those.
    /// Payouts above a BetaSkew's MaxWin are removed, so it can never be exceeded.
    /// The source skew must already be rigged, and its LossRate is ignored.
    /// </summary>
    /// <param name="odds">Natural odds, only used to split the chance between outcomes with the same payout</param>
    /// basically takes your difficulty skew and updates the table to match
    public static KenoSkew FromSkew(Skew source, double[] p, double[] o)
    {
        var maxWin = source is BetaSkew beta ? beta.MaxWin : double.MaxValue;
        var steps = p.Where(pay => pay <= maxWin).Distinct().Order().ToArray();
        if (steps.Length == 0)
            throw new ArgumentException("Every payout is above the skew's max win.", nameof(source));

        var chances = new double[steps.Length];

        var (below, belowMean) = Cumulative(source, steps[0]);
        chances[0] = below;
        for (var i = 1; i < steps.Length; i++)
        {
            var (upTo, upToMean) = Cumulative(source, steps[i]);
            var mass = upTo - below;
            var up = (upToMean - belowMean - steps[i - 1] * mass) / (steps[i] - steps[i - 1]);
            up = Math.Clamp(up, 0, Math.Max(mass, 0));
            chances[i] += up;
            chances[i - 1] += Math.Max(mass, 0) - up;
            (below, belowMean) = (upTo, upToMean);
        }

        chances[^1] += Math.Max(1 - below, 0);

        var total = chances.Sum();
        var fitted = new double[p.Length];
        for (var i = 0; i < p.Length; i++)
        {
            var step = Array.IndexOf(steps, p[i]);
            if (step < 0) continue; // above max win
            var shared = p.Select((pay, j) => pay == p[i] ? o[j] : 0).Sum();
            fitted[i] = chances[step] / total * o[i] / shared;
        }

        return new KenoSkew(p, fitted);
    }

    public override void Calibrate(double winRate)
    {
        var fl = payouts[floor];
        var naturalEv = 0.0;
        var winMass = 0.0;

        for (int i = 0; i < payouts.Length; i++)
        {
            naturalEv += payouts[i] * odds[i];
            if (payouts[i] > floor) winMass += odds[i];
        }
        // Every outcome above the lowest payout gets scaled by the same factor and the lowest payout
        // absorbs the difference. Clamped as probabilities can't go below 0 or above 1.
        var scale = naturalEv > floor ? (TargetEv - floor) / (naturalEv - floor) : 0;
        scale = winMass > 0 ? Math.Clamp(scale, 0, 1 / winMass) : 0;

        var floorMass = 1 - winMass;
        for (var i = 0; i < payouts.Length; i++)
        {
            calibrated[i] = payouts[i] > floor
                ? odds[i] * scale
                : floorMass > 0 ? odds[i] / floorMass * (1 - winMass * scale) : 0;
        }

        // If the lowest payout has no chance left to give and the average is still short, move some of every
        // outcome's chance to the highest available payout
        var ev = calibrated.Zip(payouts, (chance, payout) => chance * payout).Sum();
        var top = floor;
        for (var i = 0; i < payouts.Length; i++)
        {
            if (odds[i] > 0 && payouts[i] > payouts[top]) top = i;
        }

        if (TargetEv - ev < 1e-12 || payouts[top] <= ev) return;
        var shift = Math.Min((TargetEv - ev) / (payouts[top] - ev), 1);
        for (var i = 0; i < payouts.Length; i++) calibrated[i] *= 1 - shift;
        calibrated[top] += shift;
    }
    
    
    /// <summary>Chance of rolling at or below x, and how much of the average payout those rolls account for</summary>
    private static (double Chance, double Mean) Cumulative(Skew source, double x)
    {
        if (x <= 0) return (0, 0);
        switch (source)
        {
            case BetaSkew b:
                var mean = b.CalibratedMaxWin * b.Alpha / (b.Alpha + b.Beta);
                if (x >= b.CalibratedMaxWin) return (1, mean);
                var scaled = x / b.CalibratedMaxWin;
                return (Beta.CDF(b.Alpha, b.Beta, scaled), mean * Beta.CDF(b.Alpha + 1, b.Beta, scaled));
            case GammaSkew g:
                return (Gamma.CDF(g.Weight, g.B, x), g.Weight / g.B * Gamma.CDF(g.Weight + 1, g.B, x));
            default:
                throw new NotSupportedException($"{source.GetType().Name} can't be fitted to a payout table.");
        }
    }

    public double Pick(double r)
    {
        //essentially handles the math for cecil.consult
        for (var i = 0; i < payouts.Length; i++)
        {
            r -= calibrated[i];
            if (r < 0) return payouts[i];
        }

        return payouts[floor];
    }
}
