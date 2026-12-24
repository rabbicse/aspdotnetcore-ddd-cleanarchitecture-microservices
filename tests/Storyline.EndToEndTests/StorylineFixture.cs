namespace Storyline.EndToEndTests;

/// <summary>
/// Cases 1 and 2, once per run: registers new customers in KYC and waits for the system to decide them.
/// Rahim, Karim and Dana (names unique to this run) are cleared by Screening, verified by KYC and get a wallet; Ivan
/// Sanctioned is on Screening's demo sanctions list, so KYC rejects him and Wallet never opens one. The tests assert
/// what happened; the money-moving cases use Rahim's and Karim's wallets, which are on one Wallet shard, and the
/// cross-shard case Rahim's and Dana's, which are on different ones (<see cref="ShardPlacement"/>; with the overlay
/// "shard" they are two databases, without it one).
/// </summary>
public sealed class StorylineFixture : IAsyncLifetime
{
    public StorylineApi Api { get; } = new();

    /// <summary>Unique to this run, so reruns against a stack that already holds data never collide.</summary>
    public string Run { get; } = Guid.NewGuid().ToString("N")[..8];

    public Guid Alice { get; private set; }

    public Guid Bob { get; private set; }

    public Guid Ivan { get; private set; }

    /// <summary>A customer on the other physical shard than Alice.</summary>
    public Guid Dana { get; private set; }

    public CustomerDto AliceDecision { get; private set; } = null!;

    public CustomerDto BobDecision { get; private set; } = null!;

    public CustomerDto IvanDecision { get; private set; } = null!;

    /// <summary>Alice's wallet as it was opened (null if she was not verified).</summary>
    public WalletDto? AliceWallet { get; private set; }

    public WalletDto? BobWallet { get; private set; }

    public WalletDto? DanaWallet { get; private set; }

    public async Task InitializeAsync()
    {
        if (!StorylineEnvironment.IsConfigured)
        {
            return; // every test is skipped
        }

        Alice = await Api.RegisterAsync("Rahim", $"Uddin{Run}");
        Bob = await RegisterOnAsync("Karim", $"Ahmed{Run}", sameShardAs: Alice, same: true);
        Dana = await RegisterOnAsync("Dana", $"Khan{Run}", sameShardAs: Alice, same: false);
        Ivan = await Api.RegisterAsync("Ivan", "Sanctioned");

        var decisions = await Task.WhenAll(
            Api.WaitForDecisionAsync(Alice), Api.WaitForDecisionAsync(Bob), Api.WaitForDecisionAsync(Ivan),
            Api.WaitForDecisionAsync(Dana));
        (AliceDecision, BobDecision, IvanDecision, DanaDecision) = (decisions[0], decisions[1], decisions[2], decisions[3]);

        AliceWallet = AliceDecision.Status == "Verified" ? await Api.WaitForWalletAsync(Alice) : null;
        BobWallet = BobDecision.Status == "Verified" ? await Api.WaitForWalletAsync(Bob) : null;
        DanaWallet = DanaDecision.Status == "Verified" ? await Api.WaitForWalletAsync(Dana) : null;
    }

    public CustomerDto DanaDecision { get; private set; } = null!;

    /// <summary>
    /// Registers customers named <paramref name="firstName"/> <paramref name="lastName"/>N until KYC hands out an id
    /// on (or off) the physical shard of <paramref name="sameShardAs"/>; half the ids are on each, so a few tries do.
    /// The customers registered on the way are verified and get wallets too, and nothing uses them.
    /// </summary>
    private async Task<Guid> RegisterOnAsync(string firstName, string lastName, Guid sameShardAs, bool same)
    {
        var shard = ShardPlacement.PhysicalShardOf(sameShardAs);
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var customerId = await Api.RegisterAsync(firstName, attempt == 0 ? lastName : $"{lastName}{attempt}");
            if ((ShardPlacement.PhysicalShardOf(customerId) == shard) == same)
            {
                return customerId;
            }
        }

        throw new InvalidOperationException($"32 customers in a row landed {(same ? "off" : "on")} shard {shard}: is the shard key still xxHash64 mod 64?");
    }

    public Task DisposeAsync()
    {
        Api.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Alice's wallet id; fails the calling test if onboarding did not open it.</summary>
    public Guid AliceWalletId => (AliceWallet ?? throw new InvalidOperationException("Alice has no wallet: onboarding failed.")).WalletId;

    public Guid BobWalletId => (BobWallet ?? throw new InvalidOperationException("Bob has no wallet: onboarding failed.")).WalletId;

    public Guid DanaWalletId => (DanaWallet ?? throw new InvalidOperationException("Dana has no wallet: onboarding failed.")).WalletId;
}
