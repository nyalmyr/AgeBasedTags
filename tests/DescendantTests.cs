using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.AgeBasedTags;
using Jellyfin.Plugin.AgeBasedTags.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
public class DescendantTests
{
 [Theory] [InlineData("AGE+17","AGE+10","AGE+17",false)]
 [InlineData("AGE+10","AGE+17","AGE+17",false)]
 [InlineData("AGE+NotFound","AGE+7","AGE+NotFound",false)]
 [InlineData("AGE+17","AGE+10","AGE+10",true)]
 public async Task ChildrenCannotRetainMorePermissiveTags(string parentTag,string oldTag,string expected,bool dryRun)
 {
  var paths=new Mock<IApplicationPaths>();paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(Path.GetTempPath());paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  var plugin=new Plugin(paths.Object,Mock.Of<IXmlSerializer>());
  typeof(Plugin).GetProperty("Configuration")!.SetValue(plugin,new PluginConfiguration{TmdbApiKey="test",DryRun=dryRun});
  var series=new Series{Id=Guid.NewGuid(),Tags=new[]{parentTag}};
  var ep=new Episode{Id=Guid.NewGuid(),SeriesId=series.Id,Tags=new[]{"favorite",oldTag}};
  var season=new Season{Id=Guid.NewGuid(),SeriesId=series.Id,Tags=new[]{oldTag}};
  var lib=new Mock<ILibraryManager>();
  lib.Setup(l=>l.GetItemList(It.Is<InternalItemsQuery>(q=>q.ParentId==series.Id && q.Recursive))).Returns(new BaseItem[]{ep,season});
  var service=new AgeTagService(lib.Object,NullLogger<AgeTagService>.Instance);
  var method=typeof(AgeTagService).GetMethod("SyncDescendantsAsync",BindingFlags.Instance|BindingFlags.NonPublic);Assert.NotNull(method);
  await (Task)method.Invoke(service,new object[]{series,parentTag,CancellationToken.None})!;
  Assert.Equal(new[]{"favorite",expected},ep.Tags);Assert.Equal(new[]{expected},season.Tags);
  if (!dryRun && parentTag == "AGE+10") Assert.Equal(new[]{"AGE+17"},series.Tags);
 }
 [Fact] public async Task NewEpisodeOfAlreadyTaggedSeriesIsSynchronizedWithoutTmdb()
 {
  var paths=new Mock<IApplicationPaths>();paths.SetupGet(p=>p.PluginConfigurationsPath).Returns(Path.GetTempPath());paths.SetupGet(p=>p.PluginsPath).Returns(Path.GetTempPath());
  var plugin=new Plugin(paths.Object,Mock.Of<IXmlSerializer>());
  typeof(Plugin).GetProperty("Configuration")!.SetValue(plugin,new PluginConfiguration{TmdbApiKey="test"});
  var series=new Series{Id=Guid.NewGuid(),Tags=new[]{"AGE+17"}};
  var ep=new Episode{Id=Guid.NewGuid(),SeriesId=series.Id,Tags=Array.Empty<string>()};
  var lib=new Mock<ILibraryManager>();
  lib.Setup(l=>l.GetItemList(It.Is<InternalItemsQuery>(q=>q.ParentId==series.Id && q.Recursive))).Returns(new BaseItem[]{ep});
  var service=new AgeTagService(lib.Object,NullLogger<AgeTagService>.Instance);
  await service.TagOneAsync(series,false,"Test",CancellationToken.None);
  Assert.Equal(new[]{"AGE+17"},ep.Tags);
 }

}
