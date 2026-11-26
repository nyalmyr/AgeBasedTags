using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.AgeBasedTags;

public class AgeBasedTagsTask : IScheduledTask
{
	private readonly AgeTagService _service;

	public string Name => "AgeBasedTags - Scan (TMDB)";

	public string Key => "AgeBasedTags.Scan";

	public string Description => "Scan la bibliothèque et applique/remplace le tag AGE+{age} via TMDB selon la priorité des pays.";

	public string Category => "AgeBasedTags";

	public AgeBasedTagsTask(IServiceProvider serviceProvider)
	{
		_service = ActivatorUtilities.CreateInstance<AgeTagService>(serviceProvider, Array.Empty<object>());
	}

	public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
	{
		return Array.Empty<TaskTriggerInfo>();
	}

	public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
	{
		await _service.ScanAllAsync(progress, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
	}
}
