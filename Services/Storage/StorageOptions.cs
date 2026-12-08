using Microsoft.Extensions.Options;

namespace TuringTown.Services.Storage;

public enum StorageProvider
{
    InMemory,
    AzureBlob,
    LocalFile
}

public sealed class BlobStorageOptions
{
    /// <summary>https://account.blob.core.windows.net. Production uses managed identity with this.</summary>
    public string ServiceUri { get; set; } = "";

    public string ArchiveContainer { get; set; } = "turingtown-transcripts";

    /// <summary>Development only (for example Azurite). Never put a real connection string in appsettings.json.</summary>
    public string ConnectionString { get; set; } = "";
}

/// <summary>
/// The "Storage" section. Bot memory is always in memory (rooms are, too). Only the opt-in transcript archive can go to
/// Azure Blob or local files, and it is off by default.
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Where the transcript archive goes when <see cref="ArchiveTranscripts"/> is on.</summary>
    public StorageProvider Provider { get; set; } = StorageProvider.InMemory;

    public bool ArchiveTranscripts { get; set; }

    public BlobStorageOptions Blob { get; set; } = new();
}

public sealed class StorageOptionsValidator : IValidateOptions<StorageOptions>
{
    public ValidateOptionsResult Validate(string? name, StorageOptions options)
    {
        if (options is { ArchiveTranscripts: true, Provider: StorageProvider.AzureBlob }
            && string.IsNullOrWhiteSpace(options.Blob.ServiceUri) && string.IsNullOrWhiteSpace(options.Blob.ConnectionString))
        {
            return ValidateOptionsResult.Fail("Storage:Blob:ServiceUri is missing (or set Storage:Blob:ConnectionString for local development).");
        }

        return ValidateOptionsResult.Success;
    }
}
