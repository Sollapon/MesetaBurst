using System;
using System.Globalization;
using System.Linq;

namespace Meseta.Measurement;

// Only closed vocabularies, numeric measurements and session-local references go to Support.
// Event time is the detection clock. Item times are separate estimates on the log time axis.
public sealed record BoostEvent(Guid Session,long At,long Start,string Event)
{
    public string Target {get;init;}="session";
    public string Reason {get;init;}="";
    public string Before {get;init;}="";
    public string After {get;init;}="";
    public decimal? RegisteredMeseta {get;init;}
    public decimal? RegisteredRare {get;init;}
    public int? Burst {get;init;}
    public string Attribute {get;init;}="";
    public string Participation {get;init;}="";
    public bool? Comparable {get;init;}
    public string Basis {get;init;}="";
    public long? BaselineCount {get;init;}
    public long? BaselineHigh {get;init;}
    public decimal? BaselinePercent {get;init;}
    public long? Count {get;init;}
    public long? High {get;init;}
    public decimal? Percent {get;init;}
    public decimal? DistributionDelta {get;init;}
    public string Units {get;init;}="";
    public string Evidence {get;init;}="";
    public long? UsedAt {get;init;}
    public long? ExpectedExpiry {get;init;}
    public int? RareDelta {get;init;}
    public int? Direction {get;init;}
    public int? Required {get;init;}
    public int? Consecutive {get;init;}
    public bool Meseta {get;init;}
    public bool Rare {get;init;}
    public bool Pending {get;init;}
    public int MesetaWarnings {get;init;}
    public int MesetaClears {get;init;}
    public int RareWarnings {get;init;}
    public int RareClears {get;init;}
    public long DiagnosticFailures {get;init;}
    public long TrialFailures {get;init;}
    public string Method {get;init;}="official";
    public string Source {get;init;}="";
    public string Recent {get;init;}="";
    public double? Z {get;init;}
    public long? ObservationAt {get;init;}
    public long? TriggerAt {get;init;}
    public int? UnitGroup {get;init;}
    public string PriceState {get;init;}="";

    public string Range {get;init;}="";
    public string Criteria {get;init;}="";
    public string InitialGroup {get;init;}="";
    public string CurrentGroup {get;init;}="";
    public string Mapping {get;init;}="";
    public bool Notify {get;init;}=true;
    public bool NotifyMeseta {get;init;}=true;
    public bool NotifyRare {get;init;}=true;
    public int Withdrawals {get;init;}
    public long RawRows {get;init;}
    public long AcceptedRows {get;init;}
    public long? ReceivedAt {get;init;}
    public long? MeasurementEnd {get;init;}
    public string Timing {get;init;}="";
    public decimal? ExpectedPercent {get;init;}
    public decimal? Estimate {get;init;}
    public decimal? SettingDelta {get;init;}
    public decimal? PreviousDelta {get;init;}
    public long? MainCount {get;init;}
    public long? MainHigh {get;init;}
    public decimal? MainDelta {get;init;}
    public long? LeftCount {get;init;}
    public long? LeftHigh {get;init;}
    public decimal? LeftDelta {get;init;}
    public long? RightCount {get;init;}
    public long? RightHigh {get;init;}
    public decimal? RightDelta {get;init;}
    public long? FromRow {get;init;}
    public long? ToRow {get;init;}
    public string? MainPair {get;init;}
    public string? Scope {get;init;}
    public string? EstimateScope {get;init;}
    public string? Episode {get;init;}
    public long? PlanAt {get;init;}
    public string? Support {get;init;}
    public decimal? RecentDelta {get;init;}
    public static string Header=>string.Join('\t',
        "time","elapsed_ns","session","event","build","rule","thresholds","target","reason","before","after",
        "registered_meseta_pct","registered_rare_pct","burst","attribute","participation","comparable",
        "basis_bursts","basis_count","basis_high","basis_mean_pct","count","high","pct","distribution_delta_pp",
        "unit_prices","evidence","use_time","expected_expiry","estimated_rare_delta_pp","direction",
        "required","consecutive","any_warning","meseta_icon","rare_icon","pending",
        "meseta_warnings","meseta_clears","rare_warnings","rare_clears","log_failures",
        "method","candidate_source","recent_bursts","z","observation_time","trigger_time","unit_group","price_state",
        "trial_failures","sink_failures","write_failures","queue_rejections",
        "notify","notify_meseta","notify_rare","initial_scale","current_scale","pair_status","raw_rows","valid_rows",
        "range","criteria","withdrawals","received_at","effect_confidence",
        "expected_pct","estimated_rate","setting_delta","previous_delta","main_count","main_high","main_delta","left_count","left_high","left_delta","right_count","right_high","right_delta","first_valid","last_valid","main_pair","scope","estimate_scope","episode","plan_ns","support","last_1200_delta","measurement_end");
    static readonly string? Build=typeof(BoostEvent).Assembly.GetName().Version?.ToString(4);
    static string Time(long? ns)=>ns.HasValue?
        DateTimeOffset.UnixEpoch.AddTicks(ns.Value/100).ToLocalTime().ToString("O",CultureInfo.InvariantCulture):"";
    public string ToTsv(long failures=0,long rejected=0)
    {
        object?[] fields=[Time(At),At-Start,Session,Event,Build,ProductVersion.Specification,RareRules.Criteria,
            Target,Reason,Before,After,RegisteredMeseta,RegisteredRare,Burst,Attribute,Participation,Comparable,
            Basis,BaselineCount,BaselineHigh,BaselinePercent,Count,High,Percent,DistributionDelta,
            Units,Evidence,Time(UsedAt),Time(ExpectedExpiry),RareDelta,Direction,Required,Consecutive,
            Meseta||Rare,Meseta,Rare,Pending,MesetaWarnings,MesetaClears,RareWarnings,RareClears,failures+rejected+DiagnosticFailures+TrialFailures,
            Method,Source,Recent,Z,Time(ObservationAt),Time(TriggerAt),UnitGroup,PriceState,
            TrialFailures,DiagnosticFailures,failures,rejected,
            Notify,NotifyMeseta,NotifyRare,InitialGroup,CurrentGroup,Mapping,RawRows,AcceptedRows,
            Range,Criteria,Withdrawals,Time(ReceivedAt),Timing,
            ExpectedPercent,Estimate,SettingDelta,PreviousDelta,MainCount,MainHigh,MainDelta,LeftCount,LeftHigh,LeftDelta,RightCount,RightHigh,RightDelta,FromRow,ToRow,MainPair,Scope,EstimateScope,Episode,PlanAt,Support,RecentDelta,Time(MeasurementEnd)];
        return string.Join('\t',fields.Select(v=>Convert.ToString(v,CultureInfo.InvariantCulture)));
    }
}
