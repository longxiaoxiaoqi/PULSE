using System;
using System.Collections.Generic;
using System.Linq;

namespace Noun
{
    // Persisted per ledger. Append models only: every triple is input, cache, output in USD.
    public sealed class PhaseEstimate
    {
        static readonly string[] Models = { "gpt-6-astra", "gpt-6.1-sol", "gpt-6.2-astra", "gpt-6.3-astra",
            "gpt-6.2-sol", "gpt-6.1-terra", "gpt-6-luna" };
        static readonly int N = 3 * Models.Length;
        public long End;
        public double Origin;
        public double[] Pending = new double[N];
        public bool Incomplete;
        // Rows contain quota points followed by component costs, normalized per point.
        public List<double[]> Rows = new List<double[]>();
        public double[] Rates, Covariance;
        public double Scale, Variance, Robust, Bayesian;

        public void Begin(long end, double used)
        {
            if (End == 0 || Math.Abs(end - End) > 300)
            {
                End = end;
                Origin = used;
            }
        }

        public void ClearPending()
        {
            Pending = new double[N];
            Incomplete = false;
        }

        internal void Add(PointData e)
        {
            int index = Array.IndexOf(Models, e.Model);
            if (index < 0 || e.Unknown || e.CostParts?.Length != 3 || Pending?.Length != N)
            {
                Incomplete = true;
                return;
            }
            for (int i = 0; i < 3; i++) Pending[3 * index + i] += e.CostParts[i];
        }

        public double Combine(double median, double used)
        {
            if (!(Robust > 0 && Robust < 100000 && Bayesian > 0 && Bayesian < 100000)) return median;
            double span = Math.Max(0, used - Origin);
            double alpha = span <= 10 ? span / 20 : Math.Min(1, .5 + (span - 10) / 40);
            return (1 - alpha) * ((median + Robust + Bayesian) / 3) + alpha * Robust;
        }

        public void Learn(double delta, double usd)
        {
            // Legacy segments have no component breakdown. Never infer it from the dominant model.
            if (Incomplete || Pending?.Length != N || !(usd > 0 && delta >= 3) ||
                Math.Abs(Pending.Sum() - usd) > usd * 1e-8) return;
            if (Rows == null || Rows.Any(r => r?.Length != N + 1) ||
                Rates?.Length != N || Covariance?.Length != N * N || !(Scale > 0))
            {
                Rows = new List<double[]>();
                Scale = usd / delta;
                Variance = .16 * Scale * Scale;
                Rates = Enumerable.Repeat(1 / Scale, N).ToArray();
                Covariance = new double[N * N];
                for (int i = 0; i < N; i++) Covariance[i * N + i] = .25 / (Scale * Scale);
            }
            else UpdateRates(delta, usd / delta);

            var row = new double[N + 1];
            row[0] = delta;
            for (int i = 0; i < N; i++) row[i + 1] = Pending[i] / delta;
            Rows.Add(row);
            if (Rows.Count > 60) Rows.RemoveAt(0);
            Fit();
        }

        // Robust recursive update for quota points per dollar, with a scalar volatility estimate.
        void UpdateRates(double delta, double price)
        {
            double residual = 1;
            var projected = new double[N];
            for (int i = 0; i < N; i++)
            {
                residual -= Pending[i] / delta * Rates[i];
                Covariance[i * N + i] += Math.Pow(.04 / Scale, 2);
                for (int j = 0; j < N; j++)
                    projected[i] += Covariance[i * N + j] * Pending[j] / delta;
            }
            double noise = (.025 + 2 / (delta * delta)) * Math.Pow(Math.Max(1, Math.Abs(residual) / .3), 2);
            for (int i = 0; i < N; i++) noise += projected[i] * Pending[i] / delta;
            for (int i = 0; i < N; i++)
            {
                double gain = projected[i] / noise;
                Rates[i] = Math.Max(.01 / Scale, Rates[i] + gain * residual);
                for (int j = 0; j < N; j++) Covariance[i * N + j] -= gain * projected[j];
            }
            Variance += Math.Pow(.09 * Scale, 2);
            double k = Variance / (Variance + Scale * Scale * (.04 + 2 / (delta * delta)));
            Scale += k * Math.Max(-.6 * Scale, Math.Min(.6 * Scale, price - Scale));
            Variance *= 1 - k;
        }

        static double Median(IEnumerable<double> values)
        {
            var v = values.OrderBy(x => x).ToArray();
            return (v[v.Length / 2] + v[(v.Length - 1) / 2]) / 2;
        }

        // Fit only on completed segments. Painting and quota polls read the cached estimates.
        void Fit()
        {
            int count = Rows.Count;
            var prices = Rows.Select(r => r.Skip(1).Sum()).ToArray();
            var weights = Rows.Select((r, i) => Math.Min(r[0], 20) * Math.Pow(.5, (count - 1 - i) / 12d)).ToArray();
            double center = Median(prices);
            double spread = Math.Max(.1 * center, 1.4826 * Median(prices.Select(y => Math.Abs(y - center))));
            for (int pass = 0; pass < 8; pass++)
            {
                double total = 0, sum = 0;
                for (int t = 0; t < count; t++)
                {
                    double w = weights[t] / Math.Max(1, Math.Abs(prices[t] - center) / (1.35 * spread));
                    total += w;
                    sum += w * prices[t];
                }
                center = sum / total;
            }

            var mix = new double[N];
            for (int t = 0; t < count; t++)
                for (int i = 0; i < N; i++) mix[i] += weights[t] * Rows[t][i + 1] / prices[t];

            var beta = Enumerable.Repeat(1d, N).ToArray();
            var matrix = new double[N, N];
            var rhs = new double[N];
            for (int pass = 0; pass < 10; pass++)
            {
                // Ridge penalty pulls sparse components toward the pooled rate.
                Array.Clear(matrix, 0, matrix.Length);
                for (int i = 0; i < N; i++) matrix[i, i] = rhs[i] = 4;
                for (int t = 0; t < count; t++)
                {
                    var row = Rows[t];
                    double residual = -1;
                    for (int i = 0; i < N; i++) residual += row[i + 1] * beta[i] / center;
                    double w = weights[t] / Math.Max(1, Math.Abs(residual) / .2);
                    for (int i = 0; i < N; i++)
                    {
                        double v = w * row[i + 1] / center;
                        if (v == 0) continue;
                        rhs[i] += v;
                        for (int j = 0; j < N; j++) matrix[i, j] += v * row[j + 1] / center;
                    }
                }
                Solve(matrix, rhs);
                for (int i = 0; i < N; i++) beta[i] = Math.Max(.05, rhs[i]);
            }
            double robustRate = 0, recursiveRate = 0;
            for (int i = 0; i < N; i++)
            {
                robustRate += mix[i] * beta[i];
                recursiveRate += mix[i] * Rates[i];
            }
            Robust = 100 * center * weights.Sum() / robustRate;
            Bayesian = 100 * weights.Sum() / recursiveRate;
        }

        // Positive definite normal equations (4I + A'WA), solved in place.
        static void Solve(double[,] a, double[] b)
        {
            for (int k = 0; k < N; k++)
                for (int i = k + 1; i < N; i++)
                {
                    double f = a[i, k] / a[k, k];
                    if (f == 0) continue;
                    for (int j = k + 1; j < N; j++) a[i, j] -= f * a[k, j];
                    b[i] -= f * b[k];
                }
            for (int i = N - 1; i >= 0; i--)
            {
                for (int j = i + 1; j < N; j++) b[i] -= a[i, j] * b[j];
                b[i] /= a[i, i];
            }
        }
    }
}
