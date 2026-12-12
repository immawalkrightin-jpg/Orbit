using Orbit.Contracts.Profiler;

namespace Orbit.Contracts.Mlops;

public record MlopsStatusDto(
    bool Online,
    string ServiceUrl,
    string Status,
    bool ModelLoaded,
    string? ChampionModel,
    string? TrainedAtUtc,
    string? DataSource,
    int SampleCount,
    string? Error);

public record MlModelMetricDto(string Name, double Mae, double Rmse, double R2, bool IsChampion);

public record MlFeatureImportanceDto(string Feature, string Label, string Category, double ImportancePercent);

public record MlModelInfoDto(
    bool Online,
    string? TrainedAtUtc,
    string? DataSource,
    int SampleCount,
    int TrainRows,
    int TestRows,
    int ExperimentCount,
    string? SplitStrategy,
    string? MlflowExperiment,
    bool MlflowLogged,
    string? ChampionModel,
    List<MlModelMetricDto> Models,
    List<MlFeatureImportanceDto> FeatureImportances,
    string? Message);

public record AdvisorChatRequest(string Question, ComputationalProfileDto? Profile = null);

public record AdvisorNodePredictionDto(string NodeId, double PredictedLatencyMs);

public record AdvisorOptimizationItemDto(
    string Title,
    string Category,
    double ImpactPercent,
    string Action,
    string? WhatIfKey);

public record AdvisorChatResponse(
    string Source,
    string ChampionModel,
    string Answer,
    string PredictedGainSummary,
    string? SuggestedWhatIf,
    List<MlFeatureImportanceDto> TopMlDrivers,
    List<AdvisorNodePredictionDto> NodePredictions,
    List<AdvisorOptimizationItemDto> ProjectOptimizations,
    List<AdvisorOptimizationItemDto> InfraOptimizations);
