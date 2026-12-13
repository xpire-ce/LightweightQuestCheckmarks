using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SPT.Common.Http;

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
            var quests = JsonConvert.DeserializeObject<CatalogueQuest[]>(json);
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
                    Logger.LogWarning($"Quest catalogue unavailable. Using client quest templates. {result.Error}");
                }
                continue;
            }

            result.Index.UseServerCatalogue(result.Quests);
            _pending.Add(result.Index);
            if (!_catalogueSuccessLogged)
            {
                _catalogueSuccessLogged = true;
                Logger.LogInfo($"Received {result.Quests.Length} quest definitions from the SPT server.");
            }
        }
    }
}
