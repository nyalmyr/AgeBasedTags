using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using Jellyfin.Plugin.AgeBasedTags;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
[assembly:CollectionBehavior(DisableTestParallelization=true)]
public class ServiceTests
{
 sealed class Handler:HttpMessageHandler
 {
  public int Requests; public string Json="{\"results\":[{\"iso_3166_1\":\"US\",\"release_dates\":[{\"certification\":\"PG\"},{\"certification\":\"R\"}]}]}";
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) {Requests++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Json)});}
 }
 [Theory] [InlineData(false)] [InlineData(true)] public async Task MostRestrictiveCertificationWinsWithinCountryAndUnrelatedTagsSurvive(bool dryRun)
 {
  var paths=new Mock<IApplicationPaths>();
  paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(Path.GetTempPath());paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  var plugin=new Plugin(paths.Object,Mock.Of<IXmlSerializer>());
  typeof(Plugin).GetProperty("Configuration")!.SetValue(plugin,new Jellyfin.Plugin.AgeBasedTags.Configuration.PluginConfiguration());
  plugin.Configuration.TmdbApiKey="test";plugin.Configuration.CountryPriorityCsv="FR,US";
  if(dryRun) { var property=plugin.Configuration.GetType().GetProperty("DryRun");Assert.NotNull(property);property.SetValue(plugin.Configuration,true); }
  var lib=new Mock<ILibraryManager>();
  var handler=new Handler();using var client=new HttpClient(handler){BaseAddress=new Uri("https://api.themoviedb.org/3/")};
  var service=new AgeTagService(lib.Object,NullLogger<AgeTagService>.Instance,client);
  var item=new Movie{Id=Guid.NewGuid(),Name="Fixture",Tags=new[]{"AGENT","AGE+0"}};item.ProviderIds["Tmdb"]="1";
  var method=typeof(AgeTagService).GetMethod("ProcessItemInternalAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
  await (Task<(string,bool,string?)>)method.Invoke(service,new object[]{item,true,CancellationToken.None})!;
  if(dryRun) {Assert.Contains("AGE+0",item.Tags);lib.Verify(l=>l.UpdateItemAsync(It.IsAny<BaseItem>(),It.IsAny<BaseItem>(),It.IsAny<ItemUpdateType>(),It.IsAny<CancellationToken>()),Times.Never);return;}
  Assert.Contains("AGE+17",item.Tags);Assert.Contains("AGENT",item.Tags);Assert.DoesNotContain("AGE+0",item.Tags);
  Assert.Equal(1,handler.Requests);
 }
 [Theory] [InlineData(true)] [InlineData(false)]
 public async Task MissingClassificationNeverBecomesAgeZero(bool hasId)
 {
  var paths=new Mock<IApplicationPaths>();paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(Path.GetTempPath());paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  var plugin=new Plugin(paths.Object,Mock.Of<IXmlSerializer>());
  typeof(Plugin).GetProperty("Configuration")!.SetValue(plugin,new Jellyfin.Plugin.AgeBasedTags.Configuration.PluginConfiguration{TmdbApiKey="test"});
  var handler=new Handler{Json="{\"results\":[]}"};using var client=new HttpClient(handler){BaseAddress=new Uri("https://api.themoviedb.org/3/")};
  var lib=new Mock<ILibraryManager>();var service=new AgeTagService(lib.Object,NullLogger<AgeTagService>.Instance,client);
  var item=new Movie{Id=Guid.NewGuid(),Tags=new[]{"AGE+0","family"}};if(hasId)item.ProviderIds["Tmdb"]="1";
  await (Task<(string,bool,string?)>)typeof(AgeTagService).GetMethod("ProcessItemInternalAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,new object[]{item,true,CancellationToken.None})!;
  Assert.Equal(new[]{"family","AGE+NotFound"},item.Tags);
 }
 [Fact] public async Task MalformedResponseDoesNotChangeExistingTags()
 {
  var paths=new Mock<IApplicationPaths>();paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(Path.GetTempPath());paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  var plugin=new Plugin(paths.Object,Mock.Of<IXmlSerializer>());
  typeof(Plugin).GetProperty("Configuration")!.SetValue(plugin,new Jellyfin.Plugin.AgeBasedTags.Configuration.PluginConfiguration{TmdbApiKey="test"});
  var handler=new Handler{Json="{}"};using var client=new HttpClient(handler){BaseAddress=new Uri("https://api.themoviedb.org/3/")};
  var lib=new Mock<ILibraryManager>();var service=new AgeTagService(lib.Object,NullLogger<AgeTagService>.Instance,client);
  var item=new Movie{Id=Guid.NewGuid(),Tags=new[]{"AGE+17","family"}};item.ProviderIds["Tmdb"]="1";
  await Assert.ThrowsAsync<InvalidDataException>(async()=>await (Task<(string,bool,string?)>)typeof(AgeTagService).GetMethod("ProcessItemInternalAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,new object[]{item,true,CancellationToken.None})!);
  Assert.Equal(new[]{"AGE+17","family"},item.Tags);
  lib.Verify(l=>l.UpdateItemAsync(It.IsAny<BaseItem>(),It.IsAny<BaseItem>(),It.IsAny<ItemUpdateType>(),It.IsAny<CancellationToken>()),Times.Never);
 }

 [Theory] [InlineData(false)] [InlineData(true)] public async Task RescanDoesNotSilentlyLowerExistingAge(bool allow)
 {
  var paths=new Mock<IApplicationPaths>();paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(Path.GetTempPath());paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  var plugin=new Plugin(paths.Object,Mock.Of<IXmlSerializer>());
  typeof(Plugin).GetProperty("Configuration")!.SetValue(plugin,new Jellyfin.Plugin.AgeBasedTags.Configuration.PluginConfiguration{TmdbApiKey="test"});
  plugin.Configuration.AllowAgeDecrease=allow;
  var handler=new Handler{Json="{\"results\":[{\"iso_3166_1\":\"US\",\"release_dates\":[{\"certification\":\"G\"}]}]}"};using var client=new HttpClient(handler);
  var lib=new Mock<ILibraryManager>();var service=new AgeTagService(lib.Object,NullLogger<AgeTagService>.Instance,client);
  var item=new Movie{Id=Guid.NewGuid(),Tags=new[]{"AGE+18"}};item.ProviderIds["Tmdb"]="1";
  await (Task<(string,bool,string?)>)typeof(AgeTagService).GetMethod("ProcessItemInternalAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,new object[]{item,true,CancellationToken.None})!;
  Assert.Equal(new[]{allow ? "AGE+0" : "AGE+18"},item.Tags);
 }

}
