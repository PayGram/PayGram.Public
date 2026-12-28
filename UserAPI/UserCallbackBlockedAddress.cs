namespace PayGram.Public.UserAPI
{
	/// <summary>The values of <see cref="UserCallbackBlockedAddress.Event"/></summary>
	public static class BlockedAddressEvents
	{
		/// <summary>PayGram no longer pays withdrawals to the address</summary>
		public const string Blocked = "blocked";
		/// <summary>The address is not blocked any more</summary>
		public const string Unblocked = "unblocked";
	}

	/// <summary>The values of NetworkFamily: only what the format of the address proves, never a guess</summary>
	public static class BlockedAddressFamilies
	{
		/// <summary>Any EVM chain (Ethereum, BNB Smart Chain, Polygon...): the address is the same on all of them</summary>
		public const string Evm = "EVM";
		public const string Tron = "TRON";
		public const string Bitcoin = "BTC";
		public const string Litecoin = "LTC";
	}

	/// <summary>
	/// A withdrawal address was blocked or unblocked by PayGram (<see cref="UserCallbackTypes.BlockedAddress"/>), on every network.
	/// Sent only to the accounts PayGram enabled for it. A retry may arrive late and out of order: keep, for each address, the
	/// highest <see cref="EventId"/> you applied, and ignore an event whose EventId is not higher
	/// </summary>
	public class UserCallbackBlockedAddress
	{
		/// <summary>
		/// The id of this event: the same on every retry, higher on every later event of the same address. Compare it only between
		/// events of the same address: it does not order the events of different addresses
		/// </summary>
		public long EventId { get; set; }
		/// <summary>The id of the entry of the list: the same in its blocked and its unblocked event. An address blocked again later is a new entry, with a higher id</summary>
		public long EntryId { get; set; }
		/// <summary>"blocked" or "unblocked" (<see cref="BlockedAddressEvents"/>)</summary>
		public string Event { get; set; } = "";
		/// <summary>The address as PayGram stores it. EVM and bech32 addresses are compared in any case, any other (Tron, Bitcoin base58) exactly</summary>
		public string Address { get; set; } = "";
		/// <summary>The family of networks when the format of the address proves it (<see cref="BlockedAddressFamilies"/>), otherwise null. For information: the block is on every network</summary>
		public string? NetworkFamily { get; set; }
		/// <summary>When it was blocked, or unblocked</summary>
		public DateTime DateUtc { get; set; }
		/// <summary>The note PayGram wrote when it blocked the address; free text, may be null</summary>
		public string? Note { get; set; }
	}
}
