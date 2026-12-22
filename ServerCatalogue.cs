using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using System.Text.Json;
using SPTushonka.Common.Http;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private readonly ConcurrentQueue<(ProfileIndex Index, CatalogueQuest[] Quests, string Error)> _catalogueResults = new();
    private bool _catalogueFailureLogged;
    private bool _catalogueSuccessLogged;

    private async Task FetchCatalogue(ProfileIndex index)
    {
        try
        {
            var json = await RequestHandler.GetJsonAsync("/lightweight-quest-checkmarks/catalogue")
                .ConfigureAwait(false);
            var quests = JsonSerializer.Deserialize<CatalogueQuest[]>(json, JsonSerializerOptions.Web);
            if (quests == null)
            {
                throw new JsonException("The catalogue response was empty.");
            }

            _catalogueResults.Enqueue((index, quests, null));
        }
        catch (Exception error)
        {
            _catalogueResults.Enqueue((index, null, error.Message));
        }
    }

    private void ReceiveCatalogues()
    {
        while (_catalogueResults.TryDequeue(out var result))
        {
            if (result.Index.Failed)
            {
                continue;
            }

            if (result.Quests == null)
            {
                if (!_catalogueFailureLogged)
                {
                    _catalogueFailureLogged = true;
                    Log.LogWarning($"Quest catalogue unavailable. Using client quest templates. {result.Error}");
                }
                continue;
            }

            result.Index.UseServerCatalogue(result.Quests);
            _pending.Add(result.Index);
            if (!_catalogueSuccessLogged)
            {
                _catalogueSuccessLogged = true;
                Log.LogInfo($"Received {result.Quests.Length} quest definitions from the SPT server.");
            }
        }
    }
}
