namespace KYC.Domain.Enums;

/// <summary>What a customer document shows.</summary>
public enum DocumentKind
{
    /// <summary>A passport, national id card or driving licence.</summary>
    IdentityDocument,

    /// <summary>A photo of the customer's face, to compare with the identity document.</summary>
    Selfie,

    /// <summary>A recent utility bill or bank statement showing the address.</summary>
    ProofOfAddress
}
