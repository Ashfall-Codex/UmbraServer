using MareSynchronosShared.Utils;
using System.Collections.Generic;
using System.Text;

namespace MareSynchronosShared.Utils.Configuration;

public class StaticFilesServerConfiguration : MareConfigurationBase
{
    public bool IsDistributionNode { get; set; } = false;
    public bool NotifyMainServerDirectly { get; set; } = false;
    public Uri MainFileServerAddress { get; set; } = null;
    public Uri DistributionFileServerAddress { get; set; } = null;
    public bool DistributionFileServerForceHTTP2 { get; set; } = false;
    public int ForcedDeletionOfFilesAfterHours { get; set; } = -1;
    public double CacheSizeHardLimitInGiB { get; set; } = -1;
    public int MinimumFileRetentionPeriodInDays { get; set; } = 7;
    public int UnusedFileRetentionPeriodInDays { get; set; } = 14;
    public string CacheDirectory { get; set; }
    public int DownloadQueueSize { get; set; } = 50;
    public int DownloadTimeoutSeconds { get; set; } = 5;
    public int DownloadQueueReleaseSeconds { get; set; } = 15;
    public int DownloadQueueClearLimit { get; set; } = 15000;
    public int CleanupCheckInMinutes { get; set; } = 15;
    public bool UseColdStorage { get; set; } = false;
    public string ColdStorageDirectory { get; set; } = null;
    public double ColdStorageSizeHardLimitInGiB { get; set; } = -1;
    public int ColdStorageMinimumFileRetentionPeriodInDays { get; set; } = 30;
    public int ColdStorageUnusedFileRetentionPeriodInDays { get; set; } = 30;
    public double CacheSmallSizeThresholdKiB { get; set; } = 64;
    public double CacheLargeSizeThresholdKiB { get; set; } = 1024;
    [RemoteConfiguration]
    public Uri CdnFullUrl { get; set; } = null;
    [RemoteConfiguration]
    public ICollection<CdnShardConfiguration> CdnShardConfiguration { get; set; } = new List<CdnShardConfiguration>();

    public bool UseXAccelRedirect { get; set; } = false;
    public string XAccelRedirectPrefix { get; set; } = "/_internal/mare-files/";
    public bool UseSSI { get; set; } = false;
    public string SSIContentType { get; set; } = "application/x-block-file-list";

    public bool Bc7ConversionEnabled { get; set; } = false;
    public int Bc7ConversionBatchSize { get; set; } = 25;
    public int Bc7ConversionMaxThreads { get; set; } = 0;
    public bool Bc7ConversionFetchFromS3 { get; set; } = true;
    public int Bc7ConversionIoConcurrency { get; set; } = 16;
    public int Bc7ConversionEncodeConcurrency { get; set; } = 2;
    public int Bc7ConversionMaxSourceSizeMiB { get; set; } = 384;
    public bool Bc7ConversionUseNativeEncoder { get; set; } = true;

    public int MaxDecompressedFileSizeMiB { get; set; } = 1850;

    public bool ScalewayEnabled { get; set; } = false;
    [SensitiveConfiguration]
    public string ScalewayAccessKey { get; set; } = string.Empty;
    [SensitiveConfiguration]
    public string ScalewaySecretKey { get; set; } = string.Empty;
    public string ScalewayBucketName { get; set; } = string.Empty;
    public string ScalewayRegion { get; set; } = string.Empty;
    public string ScalewayEndpoint { get; set; } = string.Empty;

    public override string ToString()
    {
        StringBuilder sb = new();
        sb.AppendLine(base.ToString());
        sb.AppendLine($"{nameof(IsDistributionNode)} => {IsDistributionNode}");
        sb.AppendLine($"{nameof(NotifyMainServerDirectly)} => {NotifyMainServerDirectly}");
        sb.AppendLine($"{nameof(MainFileServerAddress)} => {MainFileServerAddress}");
        sb.AppendLine($"{nameof(DistributionFileServerAddress)} => {DistributionFileServerAddress}");
        sb.AppendLine($"{nameof(DistributionFileServerForceHTTP2)} => {DistributionFileServerForceHTTP2}");
        sb.AppendLine($"{nameof(ForcedDeletionOfFilesAfterHours)} => {ForcedDeletionOfFilesAfterHours}");
        sb.AppendLine($"{nameof(CacheSizeHardLimitInGiB)} => {CacheSizeHardLimitInGiB}");
        sb.AppendLine($"{nameof(UseColdStorage)} => {UseColdStorage}");
        sb.AppendLine($"{nameof(ColdStorageDirectory)} => {ColdStorageDirectory}");
        sb.AppendLine($"{nameof(ColdStorageSizeHardLimitInGiB)} => {ColdStorageSizeHardLimitInGiB}");
        sb.AppendLine($"{nameof(ColdStorageMinimumFileRetentionPeriodInDays)} => {ColdStorageMinimumFileRetentionPeriodInDays}");
        sb.AppendLine($"{nameof(ColdStorageUnusedFileRetentionPeriodInDays)} => {ColdStorageUnusedFileRetentionPeriodInDays}");
        sb.AppendLine($"{nameof(MinimumFileRetentionPeriodInDays)} => {MinimumFileRetentionPeriodInDays}");
        sb.AppendLine($"{nameof(UnusedFileRetentionPeriodInDays)} => {UnusedFileRetentionPeriodInDays}");
        sb.AppendLine($"{nameof(CacheSmallSizeThresholdKiB)} => {CacheSmallSizeThresholdKiB}");
        sb.AppendLine($"{nameof(CacheLargeSizeThresholdKiB)} => {CacheLargeSizeThresholdKiB}");
        sb.AppendLine($"{nameof(CacheDirectory)} => {CacheDirectory}");
        sb.AppendLine($"{nameof(DownloadQueueSize)} => {DownloadQueueSize}");
        sb.AppendLine($"{nameof(DownloadQueueReleaseSeconds)} => {DownloadQueueReleaseSeconds}");
        sb.AppendLine($"{nameof(CdnShardConfiguration)} => {string.Join(", ", CdnShardConfiguration)}");
        sb.AppendLine($"{nameof(UseXAccelRedirect)} => {UseXAccelRedirect}");
        sb.AppendLine($"{nameof(Bc7ConversionEnabled)} => {Bc7ConversionEnabled}");
        sb.AppendLine($"{nameof(Bc7ConversionBatchSize)} => {Bc7ConversionBatchSize}");
        sb.AppendLine($"{nameof(Bc7ConversionMaxThreads)} => {Bc7ConversionMaxThreads}");
        sb.AppendLine($"{nameof(Bc7ConversionFetchFromS3)} => {Bc7ConversionFetchFromS3}");
        sb.AppendLine($"{nameof(Bc7ConversionIoConcurrency)} => {Bc7ConversionIoConcurrency}");
        sb.AppendLine($"{nameof(Bc7ConversionEncodeConcurrency)} => {Bc7ConversionEncodeConcurrency}");
        sb.AppendLine($"{nameof(Bc7ConversionMaxSourceSizeMiB)} => {Bc7ConversionMaxSourceSizeMiB}");
        sb.AppendLine($"{nameof(Bc7ConversionUseNativeEncoder)} => {Bc7ConversionUseNativeEncoder}");
        sb.AppendLine($"{nameof(MaxDecompressedFileSizeMiB)} => {MaxDecompressedFileSizeMiB}");
        sb.AppendLine($"{nameof(ScalewayEnabled)} => {ScalewayEnabled}");
        sb.AppendLine($"{nameof(ScalewayBucketName)} => {ScalewayBucketName}");
        sb.AppendLine($"{nameof(ScalewayRegion)} => {ScalewayRegion}");
        sb.AppendLine($"{nameof(ScalewayEndpoint)} => {ScalewayEndpoint}");
        return sb.ToString();
    }
}
