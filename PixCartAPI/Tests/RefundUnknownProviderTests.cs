using BAL.Interface;
using DAL;
using Microsoft.Extensions.DependencyInjection;
using Utils.Interface;
namespace Tests;
public sealed class RefundUnknownProviderTests(ApiFactory f):ApiTest(f)
{
    [Fact]public async Task Refund_on_unknown_gateway_fails_after_8_attempts_instead_of_retrying_forever()
    {
        // A pending refund on a payment whose provider has no adapter (e.g. 'cod' via bad data) must follow the
        // designed failure path: attempts count up, the error is recorded, failed after 8. Before the fix Build
        // threw ArgumentException, ProcessRefundAsync caught only GatewayException, and the retry job re-queued the
        // refund forever with attempts rolled back to 0 (reference: tests/test_refund_unknown_provider.py).
        var user=await LoginPhone("9890000966");
        using var scope=Factory.Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<IMySqlDapperHelper>();
        var dal=scope.ServiceProvider.GetRequiredService<OrdersDAL>();
        var bal=scope.ServiceProvider.GetRequiredService<IOrdersBAL>();
        var oid=Guid.NewGuid();var pid=Guid.NewGuid();var rid=Guid.NewGuid();
        await using(var tx=await db.BeginAsync())
        {
            await dal.InsertOrderAsync(new(){Id=oid,Number="SYNTH-REFUND-GW",UserId=Guid.Parse(user.Id),Status="placed",PaymentMethod="cod",PaymentStatus="cod",ShipTo="{}",ItemsTotal=10000,GrandTotal=10000,Currency="INR",FxRate=1,Fees="[]",IdempotencyKey=Guid.NewGuid().ToString(),CreatedAt=DateTime.UtcNow,UpdatedAt=DateTime.UtcNow},tx);
            await tx.ExecuteAsync("INSERT INTO payments(id,order_id,provider,provider_order_id,amount_paise,currency,status,method,error)VALUES(@pid,@oid,'cod','',10000,'INR','captured','','')",new{pid,oid});
            await tx.ExecuteAsync("INSERT INTO refunds(id,order_id,payment_id,amount_paise,status,attempts,last_error,reason)VALUES(@rid,@oid,@pid,100,'pending',0,'','sweep unknown provider')",new{rid,oid,pid});
            await tx.CommitAsync();
        }
        for(var i=1;i<=8;i++)
        {
            await bal.ProcessRefundAsync(rid);
            var row=(await ApiFactory.DbQueryAsync<RefundRow>("SELECT status AS Status, attempts AS Attempts, last_error AS LastError FROM refunds WHERE id=@rid",new{rid})).Single();
            Assert.Equal(i,row.Attempts);
            Assert.False(string.IsNullOrEmpty(row.LastError));
            Assert.Equal(i>=8?"failed":"pending",row.Status);
        }
        await bal.ProcessRefundAsync(rid); // a retry after failed is a no-op
        var after=(await ApiFactory.DbQueryAsync<RefundRow>("SELECT status AS Status, attempts AS Attempts, last_error AS LastError FROM refunds WHERE id=@rid",new{rid})).Single();
        Assert.Equal("failed",after.Status);Assert.Equal(8,after.Attempts);
    }
    public sealed class RefundRow{public string Status{get;set;}="";public int Attempts{get;set;}public string LastError{get;set;}="";}
}
