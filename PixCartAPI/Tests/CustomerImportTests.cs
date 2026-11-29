using System.Text;
namespace Tests;
public class CustomerImportTests(ApiFactory f) : ApiTest(f)
{
    private const string Csv =
        "name,phone,email,marketing,tags,note\n" +
        "Asha Rao,9770000001,asha@example.com,yes,VIP;wholesale,\"Met at the fair, Salem\"\n" +
        "Bala K,97700 00002,,no,,\n" +
        "X,9770000003,,,,\n" +
        "Chitra,12345,,,,\n" +
        "Dev Anand,9770000004,not-an-email,,,\n" +
        "Asha Again,9770000001,,,,\n" +
        "Existing Person,9770000099,,,,\n";
    private static MultipartFormDataContent Form(byte[] b) { var m = new MultipartFormDataContent(); m.Add(new ByteArrayContent(b), "file", "c.csv"); return m; }

    [Fact]
    public async Task Customer_import_checks_first_saves_second_and_refuses_bad_input()
    {
        var admin = await Admin();
        await LoginPhone("9770000099", "Existing Person");
        var r = await admin.Post("/api/admin/customers/import", Form(Encoding.UTF8.GetBytes(Csv)));
        Assert.True(r.Status == 200, r.Text);
        var st = r.Json["rows"]!.AsArray().ToDictionary(x => x!["row"]!.GetValue<int>(), x => x!["status"]!.GetValue<string>());
        Assert.Equal(["new", "new", "invalid", "invalid", "invalid", "duplicate", "exists"], Enumerable.Range(2, 7).Select(i => st[i]).ToArray());
        Assert.Equal(2, r.Json["new"]!.GetValue<int>()); Assert.Equal(0, r.Json["created"]!.GetValue<int>());
        Assert.Equal(0L, await ApiFactory.DbScalarAsync<long>("SELECT COUNT(*) FROM users WHERE phone='9770000001'"));

        r = await admin.Post("/api/admin/customers/import?dry_run=false", Form(Encoding.UTF8.GetBytes(Csv)));
        Assert.True(r.Status == 200 && r.Json["created"]!.GetValue<int>() == 2, r.Text);
        Assert.Equal("Met at the fair, Salem", await ApiFactory.DbScalarAsync<string>("SELECT staff_note FROM users WHERE phone='9770000001'"));
        Assert.Equal("asha@example.com", await ApiFactory.DbScalarAsync<string>("SELECT email FROM users WHERE phone='9770000001'"));
        Assert.Contains("wholesale", await ApiFactory.DbScalarAsync<string>("SELECT CAST(staff_tags AS CHAR) FROM users WHERE phone='9770000001'"));
        r = await admin.Post("/api/admin/customers/import?dry_run=false", Form(Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal(0, r.Json["created"]!.GetValue<int>());

        Assert.Equal(400, (await admin.Post("/api/admin/customers/import", Form(Encoding.UTF8.GetBytes("name,city\nA,B\n")))).Status);
        Assert.Equal(400, (await admin.Post("/api/admin/customers/import", Form([0xff, 0xfe, 0x00, 0x62]))).Status);
        var big = "name,phone\n" + string.Concat(Enumerable.Range(0, 501).Select(i => $"Person {i},98765{i:00000}\n"));
        Assert.Equal(400, (await admin.Post("/api/admin/customers/import", Form(Encoding.UTF8.GetBytes(big)))).Status);
        var shopper = await LoginPhone("9770000777", "Shopper");
        Assert.Equal(403, (await shopper.Post("/api/admin/customers/import", Form(Encoding.UTF8.GetBytes(Csv)))).Status);
        Assert.Equal(403, (await shopper.Get("/api/admin/customers/import-template.csv")).Status);
    }
}
