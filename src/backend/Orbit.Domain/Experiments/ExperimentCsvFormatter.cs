using System.Globalization;
using System.Text;

namespace Orbit.Domain.Experiments;

/// <summary>Serializes experiment samples into an ML-ready CSV (invariant culture, RFC 4180 escaping).</summary>
public static class ExperimentCsvFormatter
{
    public const string Header =
        "experiment_id,workload_name,scheduling_strategy,routing_strategy,captured_at_utc,node_id,instance_id," +
        "node_cpu_percent,node_used_ram_mb,node_rtt_ms,target_rps,concurrency,latency_ms,upstream_ms," +
        "http_status_code,retries,succeeded";

    public static string Format(ExperimentRun run, IReadOnlyList<ExperimentSample> samples)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(Header.Length + samples.Count * 160);
        sb.Append(Header).Append('\n');

        foreach (var s in samples)
        {
            sb.Append(Escape(s.ExperimentId)).Append(',')
              .Append(Escape(run.WorkloadName)).Append(',')
              .Append(Escape(run.SchedulingStrategy)).Append(',')
              .Append(Escape(run.RoutingStrategy)).Append(',')
              .Append(s.CapturedAtUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", inv)).Append(',')
              .Append(Escape(s.NodeId)).Append(',')
              .Append(Escape(s.InstanceId)).Append(',')
              .Append(Num(s.NodeCpuPercent)).Append(',')
              .Append(s.NodeUsedRamMb?.ToString(inv) ?? "").Append(',')
              .Append(Num(s.NodeRttMs)).Append(',')
              .Append(s.TargetRps.ToString(inv)).Append(',')
              .Append(s.Concurrency.ToString(inv)).Append(',')
              .Append(s.LatencyMs.ToString(inv)).Append(',')
              .Append(Num(s.UpstreamMs)).Append(',')
              .Append(s.HttpStatusCode.ToString(inv)).Append(',')
              .Append(s.Retries.ToString(inv)).Append(',')
              .Append(s.Succeeded ? '1' : '0')
              .Append('\n');
        }

        return sb.ToString();
    }

    private static readonly char[] SpecialChars = [',', '"', '\r', '\n'];

    private static string Num(double? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.IndexOfAny(SpecialChars) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
