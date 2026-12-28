namespace PayGram.Public.UserAPI
{
	public enum UserCallbackTypes
	{
		/// <summary>
		/// The type of the callback after a transaction happened
		/// </summary>
		BalanceInfo = 0,
		/// <summary>
		/// The type of the callback after a withdraw transaction happened
		/// </summary>
		WithdrawInfo = 1,
		/// <summary>
		/// The type of the callback after an invoice was either paid to this user
		/// </summary>
		InvoiceInfoCredited = 2,
		InvoiceInfoDebited = 5,
		/// <summary>
		/// The type of the callback to represent a basic response
		/// </summary>
		CallbackInfo = 3,
		/// <summary>
		/// Received when the user sent an amount through the direct transfer
		/// </summary>
		MoneySent = 4,
		/// <summary>
		/// Received when a booked statement-export report is ready to be downloaded (or failed)
		/// </summary>
		ReportReady = 6,
		/// <summary>
		/// Received by the issuer of a payment request nobody paid within its validity: the invoice is Expired and
		/// cannot be paid any more. The details are in ExpiredInfo.
		/// </summary>
		InvoiceExpired = 7,
		/// <summary>
		/// A withdrawal address was blocked or unblocked by PayGram. Sent only to the accounts PayGram enabled for it.
		/// The details are in BlockedAddressInfo.
		/// </summary>
		BlockedAddress = 8
	}
}
