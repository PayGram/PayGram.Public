using PayGram.Public.UserAPI;

namespace PayGram.Public.Responses
{
	/// <summary>A withdrawal address PayGram blocks now, on every network</summary>
	public class BlockedAddressInfo
	{
		/// <summary>The id of the entry, as in its callbacks</summary>
		public long EntryId { get; set; }
		/// <summary>The EventId of its blocked event: apply it as if that callback arrived</summary>
		public long EventId { get; set; }
		/// <summary>The address as PayGram stores it, as in the callbacks</summary>
		public string Address { get; set; } = "";
		/// <summary>As <see cref="UserCallbackBlockedAddress.NetworkFamily"/></summary>
		public string? NetworkFamily { get; set; }
		/// <summary>When it was blocked; null for an old entry without a date</summary>
		public DateTime? DateUtc { get; set; }
		public string? Note { get; set; }
	}

	/// <summary>
	/// Returned by <c>GetBlockedAddresses</c>: a page of the addresses blocked now. An account not enabled for the blocked
	/// address callbacks gets <see cref="ResponseCodes.AuthError"/>.
	/// </summary>
	public class ResponseBlockedAddresses : PaygramResponse
	{
		public List<BlockedAddressInfo> Addresses { get; set; } = new();
		/// <summary>Whether there is another page: ask it with <see cref="NextAfterId"/></summary>
		public bool HasMore { get; set; }
		/// <summary>The AfterId of the next page</summary>
		public long NextAfterId { get; set; }

		public ResponseBlockedAddresses() : base(PaygramResponseTypes.ResponseBlockedAddresses) { }
		public ResponseBlockedAddresses(ResponseCodes code) : base(PaygramResponseTypes.ResponseBlockedAddresses, code) { }
		public ResponseBlockedAddresses(string msg, ResponseCodes code) : base(msg, PaygramResponseTypes.ResponseBlockedAddresses, code) { }
	}
}
