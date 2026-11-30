namespace Dare.Arenas.Core;

/// <summary>A Glicko-2 rating on the Glicko scale: rating (1500 to start), rating deviation and volatility.</summary>
public readonly record struct GlickoRating(double Rating, double Rd, double Volatility)
{
    public static readonly GlickoRating Start = new(1500, 350, 0.06);
}

/// <summary>
/// Glicko-2 (Glickman, "Example of the Glicko-2 system", 2013). Each rated match is one rating period. Pure.
/// </summary>
public static class Glicko2
{
    public const double Tau = 0.5;
    public const double MaxRd = 350;
    private const double Scale = 173.7178, Epsilon = 0.000001;

    /// <summary>The rating after one period with these games (score 1 win, 0.5 draw, 0 loss); none only raises RD.</summary>
    public static GlickoRating Update(GlickoRating me, IReadOnlyList<(GlickoRating Opponent, double Score)> games)
    {
        var mu = (me.Rating - 1500) / Scale;
        var phi = me.Rd / Scale;
        var sigma = me.Volatility;
        if (games.Count == 0) return me with { Rd = Math.Min(MaxRd, Math.Sqrt(phi * phi + sigma * sigma) * Scale) };

        double vInv = 0, deltaSum = 0;
        foreach (var (opp, score) in games)
        {
            var muJ = (opp.Rating - 1500) / Scale;
            var g = G(opp.Rd / Scale);
            var e = 1 / (1 + Math.Exp(-g * (mu - muJ)));
            vInv += g * g * e * (1 - e);
            deltaSum += g * (score - e);
        }
        var v = 1 / vInv;
        var delta = v * deltaSum;

        // the new volatility (step 5, the Illinois algorithm)
        var a = Math.Log(sigma * sigma);
        double F(double x)
        {
            var ex = Math.Exp(x);
            var d = phi * phi + v + ex;
            return ex * (delta * delta - phi * phi - v - ex) / (2 * d * d) - (x - a) / (Tau * Tau);
        }
        double A = a, B;
        if (delta * delta > phi * phi + v) B = Math.Log(delta * delta - phi * phi - v);
        else
        {
            var k = 1;
            while (F(a - k * Tau) < 0) k++;
            B = a - k * Tau;
        }
        double fA = F(A), fB = F(B);
        for (var i = 0; i < 100 && Math.Abs(B - A) > Epsilon; i++)
        {
            var C = A + (A - B) * fA / (fB - fA);
            var fC = F(C);
            if (fC * fB <= 0) { A = B; fA = fB; } else fA /= 2;
            B = C; fB = fC;
        }
        var newSigma = Math.Exp(A / 2);

        var phiStar = Math.Sqrt(phi * phi + newSigma * newSigma);
        var newPhi = 1 / Math.Sqrt(1 / (phiStar * phiStar) + 1 / v);
        var newMu = mu + newPhi * newPhi * deltaSum;
        return new GlickoRating(newMu * Scale + 1500, Math.Min(MaxRd, newPhi * Scale), newSigma);
    }

    /// <summary>RD grown for <paramref name="periods"/> periods without games (capped at 350).</summary>
    public static GlickoRating Idle(GlickoRating r, double periods)
    {
        if (periods <= 0) return r;
        var phi = r.Rd / Scale;
        return r with { Rd = Math.Min(MaxRd, Math.Sqrt(phi * phi + periods * r.Volatility * r.Volatility) * Scale) };
    }

    private static double G(double phi) => 1 / Math.Sqrt(1 + 3 * phi * phi / (Math.PI * Math.PI));
}
