namespace KYC.Domain.Enums;

/// <summary>Where a customer document is in its upload.</summary>
public enum DocumentStatus
{
    /// <summary>An upload was requested; the file is not confirmed yet.</summary>
    Pending,

    /// <summary>The file is in storage and matches what was declared.</summary>
    Uploaded
}
