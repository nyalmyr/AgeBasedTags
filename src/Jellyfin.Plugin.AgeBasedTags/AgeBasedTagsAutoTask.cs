using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.AgeBasedTags.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AgeBasedTags;

public class AgeBasedTagsAutoTask : IScheduledTask
{
	private static int _subscribed;

	private readonly ILibraryManager _libraryManager;

	private readonly AgeTagService _service;

	private readonly ILogger<AgeBasedTagsAutoTask> _logger;

	private readonly ConcurrentDictionary<Guid, byte> _inFlight = new ConcurrentDictionary<Guid, byte>();

	public string Name => "AgeBasedTags - Auto (library hook)";

	public string Key => "AgeBasedTags.Auto";

	public string Description => "S'abonne à ItemAdded/ItemUpdated. Taggue seulement les nouveaux éléments (pas de rescan).";

	public string Category => "AgeBasedTags";

	public AgeBasedTagsAutoTask(IServiceProvider serviceProvider, ILibraryManager libraryManager, ILogger<AgeBasedTagsAutoTask> logger)
	{
		_libraryManager = libraryManager;
		_logger = logger;
		_service = ActivatorUtilities.CreateInstance<AgeTagService>(serviceProvider, Array.Empty<object>());
		EnsureSubscribed();
	}

	public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
	{
		if (TryFindTriggerType("startup", out var type))
		{
			return new TaskTriggerInfo[1]
			{
				new TaskTriggerInfo
				{
					Type = type
				}
			};
		}
		return Array.Empty<TaskTriggerInfo>();
	}

	public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
	{
		EnsureSubscribed();
		return Task.CompletedTask;
	}

	private void EnsureSubscribed()
	{
		if (Interlocked.Exchange(ref _subscribed, 1) == 1)
		{
			return;
		}
		try
		{
			_libraryManager.ItemAdded += OnItemChanged;
			_libraryManager.ItemUpdated += OnItemChanged;
			_logger.LogInformation("AgeBasedTags: hooks enabled (ItemAdded + ItemUpdated).");
		}
		catch (Exception exception)
		{
			_logger.LogError(exception, "AgeBasedTags: failed to subscribe to library events.");
		}
	}

	private void OnItemChanged(object? sender, ItemChangeEventArgs e)
	{
		PluginConfiguration pluginConfiguration = Plugin.Instance?.Configuration ?? new PluginConfiguration();
		if (!pluginConfiguration.AutoTagNewItemsOnly || e.Item == null || AgeTagService.IsWriting(e.Item.Id))
		{
			return;
		}
		BaseItem? target = ResolveTarget(e.Item);
		if (target == null)
		{
			return;
		}
		string tagPrefix = (string.IsNullOrWhiteSpace(pluginConfiguration.TagPrefix) ? "AGE+" : pluginConfiguration.TagPrefix.Trim());
		if ((HasFinalAgeTag(target, tagPrefix) && e.Item is not Episode && e.Item is not Season) || !_inFlight.TryAdd(target.Id, 0))
		{
			return;
		}
		Task.Run(async delegate
		{
			try
			{
				await WaitThenTagAsync(target.Id).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception exception)
			{
				_logger.LogError(exception, "AgeBasedTags: error while processing item JFId={Id}", target.Id);
			}
			finally
			{
				_inFlight.TryRemove(target.Id, out var _);
			}
		});
	}

	private BaseItem? ResolveTarget(BaseItem item)
	{
		if (item is Movie || item is Series)
		{
			return item;
		}
		var val = item as Episode;
		if (val != null && val.SeriesId != Guid.Empty)
		{
			return _libraryManager.GetItemById(val.SeriesId);
		}
		var val2 = item as Season;
		if (val2 != null && val2.SeriesId != Guid.Empty)
		{
			return _libraryManager.GetItemById(val2.SeriesId);
		}
		return null;
	}

	private static bool HasFinalAgeTag(BaseItem item, string tagPrefix)
	{
		string? text = (item.Tags ?? Array.Empty<string>()).FirstOrDefault((string x) => AgeTagService.IsAgeTag(x, tagPrefix));
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		return !text.EndsWith("NotFound", StringComparison.OrdinalIgnoreCase);
	}

	private async Task WaitThenTagAsync(Guid itemId)
	{
		TimeSpan delay = TimeSpan.FromSeconds(10L);
		for (int attempt = 1; attempt <= 6; attempt++)
		{
			BaseItem? itemById = _libraryManager.GetItemById(itemId);
			if (itemById == null)
			{
				return;
			}
			if (HasTmdbId(itemById))
			{
				await _service.TagOneAsync(itemById, forceRetag: false, "NewItem", CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			await Task.Delay(delay).ConfigureAwait(continueOnCapturedContext: false);
		}
		BaseItem? itemById2 = _libraryManager.GetItemById(itemId);
		if (itemById2 != null)
		{
			await _service.TagOneAsync(itemById2, forceRetag: false, "NewItem", CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private static bool HasTmdbId(BaseItem item)
	{
		if (item.ProviderIds == null)
		{
			return false;
		}
		if (!item.ProviderIds.TryGetValue("Tmdb", out var value) || !int.TryParse(value, out var result))
		{
			if (item.ProviderIds.TryGetValue("TMDb", out var value2))
			{
				return int.TryParse(value2, out result);
			}
			return false;
		}
		return true;
	}

	private static bool TryFindTriggerType(string contains, out TaskTriggerInfoType type)
	{
		foreach (object value in Enum.GetValues(typeof(TaskTriggerInfoType)))
		{
			string? name = Enum.GetName(typeof(TaskTriggerInfoType), value);
			if (!string.IsNullOrWhiteSpace(name) && name.Contains(contains, StringComparison.OrdinalIgnoreCase))
			{
				type = (TaskTriggerInfoType)(int)(TaskTriggerInfoType)value;
				return true;
			}
		}
		type = (TaskTriggerInfoType)0;
		return false;
	}
}
