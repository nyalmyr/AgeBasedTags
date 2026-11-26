using System;
using System.Net;
using System.Collections.Generic;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.AgeBasedTags;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
public class HttpTests
{
 sealed class Handler : HttpMessageHandler
 {
  readonly HttpStatusCode code;
  public Handler(HttpStatusCode code) => this.code=code;
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct) => Task.FromResult(new HttpResponseMessage(code){Content=new StringContent("{}")});
 }
 [Theory] [InlineData(401)] [InlineData(429)] [InlineData(500)]
 public async Task FailureMustNotBecomeUnknownRating(int status)
 {
  using var client=new HttpClient(new Handler((HttpStatusCode)status));
  var service=new AgeTagService(null!,NullLogger<AgeTagService>.Instance,client);
  var method=typeof(AgeTagService).GetMethod("FetchCertificationsAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
  await Assert.ThrowsAsync<HttpRequestException>(async()=>await (Task<Dictionary<string,List<string>>>)method.Invoke(service,new object[]{"test",1,true,CancellationToken.None})!);
 }
}
