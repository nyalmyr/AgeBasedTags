using System;
using System.Reflection;
using Jellyfin.Plugin.AgeBasedTags;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
public class RegressionTests
{
 [Theory]
 [InlineData("AGENT",false)] [InlineData("AGE OF EMPIRES",false)]
 [InlineData("AGE+12",true)] [InlineData("AGE+NotFound",true)]
 [InlineData("AGE+invalid",false)] [InlineData("AGE+-1",false)]
 public void OnlyOwnAgeTagsAreManaged(string tag,bool expected) => Assert.Equal(expected,
  (bool)typeof(AgeTagService).GetMethod("IsAgeTag",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{tag,"AGE+"})!);
 [Theory] [InlineData("AGENT")] [InlineData("AGE+invalid")]
 public void UnrelatedTagDoesNotPreventAutomaticClassification(string tag)
 {
  var item=new MediaBrowser.Controller.Entities.Movies.Movie{Tags=new[]{tag}};
  Assert.False((bool)typeof(AgeBasedTagsAutoTask).GetMethod("HasFinalAgeTag",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,new object[]{item,"AGE+"})!);
 }
 [Fact] public void InvalidMappingStopsInsteadOfRetaggingLibraryAsUnknown()
 {
  var mapping=typeof(AgeTagService).GetNestedType("MappingRoot",BindingFlags.NonPublic)!;
  Assert.Throws<TargetInvocationException>(()=>mapping.GetMethod("TryParse")!.Invoke(null,new object[]{"{broken",NullLogger.Instance}));
 }
 [Theory] [InlineData(-1)] [InlineData(100)]
 public void InvalidAgesAreRejected(int age)
 {
  var mapping=typeof(AgeTagService).GetNestedType("MappingRoot",BindingFlags.NonPublic)!;
  var obj=mapping.GetMethod("TryParse")!.Invoke(null,new object[]{"{\"countries\":{\"US\":{\"map\":{\"X\":"+age+"}}}}",NullLogger.Instance});
  object[] args={"US","X",0};
  Assert.False((bool)mapping.GetMethod("TryResolveAge")!.Invoke(obj,args)!);
 }
}
