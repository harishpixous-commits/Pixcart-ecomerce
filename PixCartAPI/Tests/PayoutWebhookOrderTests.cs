using Microsoft.Extensions.DependencyInjection;
namespace Tests;
/// <summary>RazorpayX events arrive out of order: a late "processed" must not pay a payout we already failed.</summary>
public class PayoutWebhookOrderTests(ApiFactory f) : ApiTest(f)
{
    [Fact]
    public async Task A_late_processed_event_does_not_pay_a_failed_payout()
    {
        var admin = await Admin();
        Assert.Equal(200, (await admin.Put("/api/admin/integrations/razorpayx", new { values = new { account_number = "1234567890", webhook_secret = "xsecret" }, password = AdminPassword })).Status);
        var (_, _, sellerId) = await CheckoutRulesTests.ShirtInStock("9400000207", "payout-order-shirt");
        var id = Guid.NewGuid();
        await ApiFactory.DbExecAsync(
            "INSERT INTO payouts (number, seller_id, amount, status, mode, utr, provider_payout_id, failure_reason, bank_snapshot, paid_at, id, created_at, updated_at) " +
            "VALUES ('PO-SYNTH-ORD', @sellerId, 150000, 'processing', 'razorpayx', '', 'pout_ORD_1', '', CAST('{\"account_last4\": \"9012\"}' AS JSON), NULL, @id, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))", new { sellerId, id });
        async Task<int> Send(string evt, string extra, string eventId)
        {
            var raw = "{\"event\":\"" + evt + "\",\"payload\":{\"payout\":{\"entity\":{\"id\":\"pout_ORD_1\"" + extra + "}}}}";
            var sig = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes("xsecret"), System.Text.Encoding.UTF8.GetBytes(raw)));
            var res = await Factory.Browser().SendAsync(HttpMethod.Post, "/api/webhooks/razorpayx", new StringContent(raw, System.Text.Encoding.UTF8, "application/json"),
                headers: new() { ["x-razorpay-signature"] = sig, ["x-razorpay-event-id"] = eventId });
            return res.Status;
        }
        Assert.Equal(200, await Send("payout.failed", ",\"status_details\":{\"description\":\"Beneficiary bank is down\"}", "evt_ord_1"));
        Assert.Equal(200, await Send("payout.processed", ",\"utr\":\"UTRLATE\"", "evt_ord_2"));   // arrives after the failure
        Assert.Equal("failed", await ApiFactory.DbScalarAsync<string>("SELECT status FROM payouts WHERE id = @id", new { id }));
        Assert.Equal("", await ApiFactory.DbScalarAsync<string>("SELECT utr FROM payouts WHERE id = @id", new { id }));
    }
}
