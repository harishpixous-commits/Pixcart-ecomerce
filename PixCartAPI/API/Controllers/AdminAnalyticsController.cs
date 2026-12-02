using System.ComponentModel.DataAnnotations;
using API.Infrastructure;
using BAL.Interface;
using Microsoft.AspNetCore.Mvc;
namespace API.Controllers;
[ApiController,SignedIn,Route("/api/admin/analytics")]
public class AdminAnalyticsController(IAdminAnalyticsBAL bal,ICatalogBAL catalog,IAccessBAL access,ICurrentUser me):ControllerBase
{
    [HttpGet("")]public async Task<object> Read([FromQuery,Range(7,365)]int days=30)=>await bal.ReadAsync(await me.RequireAsync(),days);
    [HttpGet("search"),RouteGuard("perm:dashboard")]public async Task<object> SearchAnalytics([FromQuery,Range(7,365)]int days=30){await access.RequireAsync(await me.RequireAsync(),"dashboard");return await catalog.SearchAnalyticsAsync(days);}
}
