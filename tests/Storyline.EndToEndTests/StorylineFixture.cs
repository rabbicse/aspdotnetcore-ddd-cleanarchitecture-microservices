namespace Storyline.EndToEndTests;

/// <summary>
/// Cases 1 and 2, once per run: registers three new customers in KYC and waits for the system to decide them.
/// Rahim and Karim (names unique to this run) are cleared by Screening, verified by KYC and get a wallet; Ivan
/// Sanctioned is on Screening's demo sanctions list, so KYC rejects him and Wallet never opens one. The tests assert
/// what happened; the money-moving cases use Rahim's and Karim's wallets.
/// </summary>
public sealed class StorylineFixture : IAsyncLifetime
{
    public StorylineApi Api { get; } = new();

    /// <summary>Unique to this run, so reruns against a stack that already holds data never collide.</summary>
    public string Run { get; } = Guid.NewGuid().ToString("N")[..8];

    public Guid Alice { get; private set; }

    public Guid Bob { get; private set; }

    public Guid Ivan { get; private set; }

    public CustomerDto AliceDecision { get; private set; } = null!;

    public CustomerDto BobDecision { get; private set; } = null!;

    public CustomerDto IvanDecision { get; private set; } = null!;

    /// <summary>Alice's wallet as it was opened (null if she was not verified).</summary>
    public WalletDto? AliceWallet { get; private set; }

    public WalletDto? BobWallet { get; private set; }

    public async Task InitializeAsync()
    {
        if (!StorylineEnvironment.IsConfigured)
        {
            return; // every test is skipped
        }

        Alice = await Api.RegisterAsync("Rahim", $"Uddin{Run}");
        Bob = await Api.RegisterAsync("Karim", $"Ahmed{Run}");
        Ivan = await Api.RegisterAsync("Ivan", "Sanctioned");

        var decisions = await Task.WhenAll(
            Api.WaitForDecisionAsync(Alice), Api.WaitForDecisionAsync(Bob), Api.WaitForDecisionAsync(Ivan));
        (AliceDecision, BobDecision, IvanDecision) = (decisions[0], decisions[1], decisions[2]);

        AliceWallet = AliceDecision.Status == "Verified" ? await Api.WaitForWalletAsync(Alice) : null;
        BobWallet = BobDecision.Status == "Verified" ? await Api.WaitForWalletAsync(Bob) : null;
    }

    public Task DisposeAsync()
    {
        Api.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Alice's wallet id; fails the calling test if onboarding did not open it.</summary>
    public Guid AliceWalletId => (AliceWallet ?? throw new InvalidOperationException("Alice has no wallet: onboarding failed.")).WalletId;

    public Guid BobWalletId => (BobWallet ?? throw new InvalidOperationException("Bob has no wallet: onboarding failed.")).WalletId;
}
