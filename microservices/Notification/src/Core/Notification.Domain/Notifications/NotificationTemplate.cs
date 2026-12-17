namespace Notification.Domain.Notifications;

/// <summary>What a notification tells the customer. One template per message; a transfer has one for each side.</summary>
public enum NotificationTemplate
{
    /// <summary>The wallet is open (<c>wallet.opened.v1</c>).</summary>
    Welcome = 1,

    /// <summary>KYC rejected the customer (<c>kyc.customer-rejected.v1</c>).</summary>
    KycRejected = 2,

    /// <summary>A top-up was credited (<c>wallet.topped-up.v1</c>).</summary>
    ToppedUp = 3,

    /// <summary>The sender's side of a completed transfer (<c>wallet.transfer-completed.v1</c>).</summary>
    TransferSent = 4,

    /// <summary>The recipient's side of a completed transfer (<c>wallet.transfer-completed.v1</c>).</summary>
    TransferReceived = 5,

    /// <summary>A transfer was rejected and the hold released (<c>wallet.transfer-rejected.v1</c>).</summary>
    TransferRejected = 6,

    /// <summary>The bank paid a withdrawal out (<c>wallet.withdrawal-completed.v1</c>).</summary>
    WithdrawalCompleted = 7,

    /// <summary>A withdrawal failed and the hold was released (<c>wallet.withdrawal-failed.v1</c>).</summary>
    WithdrawalFailed = 8,
}
