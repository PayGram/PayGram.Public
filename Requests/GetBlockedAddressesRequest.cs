namespace PayGram.Public.Requests
{
	/// <summary>
	/// Request body for <c>GetBlockedAddresses</c>: a page of the withdrawal addresses PayGram blocks now, by entry id.
	/// Only for the accounts PayGram enabled for the blocked address callbacks.
	/// </summary>
	public class GetBlockedAddressesRequest
	{
		public const int LIMIT_DEFAULT = 100;
		public const int LIMIT_MAX = 500;

		/// <summary>0 for the first page, then the <c>NextAfterId</c> of the page before</summary>
		public long AfterId { get; set; }
		/// <summary>The addresses per page, 1 to <see cref="LIMIT_MAX"/>; 0 or missing: <see cref="LIMIT_DEFAULT"/></summary>
		public int Limit { get; set; }
	}
}
