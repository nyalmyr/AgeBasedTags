using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.AgeBasedTags.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.AgeBasedTags;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
	public static Plugin? Instance { get; private set; }

	public override string Name => "AgeBasedTags";

	public override Guid Id => Guid.Parse("2f1874b0-aef7-4835-90d6-525360789152");

	public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
		: base(applicationPaths, xmlSerializer)
	{
		Instance = this;
	}

	public IEnumerable<PluginPageInfo> GetPages()
	{
		return new PluginPageInfo[1]
		{
			new PluginPageInfo
			{
				Name = "configPage",
				EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", ((object)this).GetType().Namespace)
			}
		};
	}
}
