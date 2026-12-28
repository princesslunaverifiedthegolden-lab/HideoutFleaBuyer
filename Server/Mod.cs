using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Commerce;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Eft.Trade;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Services.Ragfair;
using SPTarkov.Server.Core.Utils;

namespace HideoutFleaBuyer.Server
{
    public record ModMetadata : IModMetadata
    {
        public string ModGuid { get; init; } = "com.hideoutfleabuyer.server";
        public string Name { get; init; } = "HideoutFleaBuyer";
        public string Author { get; init; } = "you";
        public List<string>? Contributors { get; init; }
        public SemanticVersioning.Version Version { get; init; } = new("1.1.0");
        public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
        public List<string>? Incompatibilities { get; init; }
        public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
        public string? Url { get; init; }
        public string License { get; init; } = "MIT";
        public bool HasPrepatcher { get; init; } = false;
    }

    public record PlanRequest : IRequestData
    {
        [JsonPropertyName("areaType")]
        public int AreaType { get; set; }

        /// <summary>Item template id to how many the player still lacks</summary>
        [JsonPropertyName("missing")]
        public Dictionary<string, int>? Missing { get; set; }
    }

    /// <summary>One offer that could be bought from. Kept apart from SPT's types so the choice is easy to test.</summary>
    public sealed record Candidate(string OfferId, string Currency, double UnitPrice, double UnitRoubles, int Available);

    public sealed record Pick(Candidate Offer, int Count)
    {
        public double Price => Math.Ceiling(Offer.UnitPrice * Count);
    }

    public static class OfferPicker
    {
        /// <summary>
        /// Cheapest rouble value per item first. Every offer here can be split, so that gives the lowest total.
        /// Dollars and euros are only spent if the player has them. The wallet is reduced by what is picked.
        /// </summary>
        public static List<Pick> Choose(IEnumerable<Candidate> offers, int needed, string roubles, Dictionary<string, double> wallet)
        {
            var picks = new List<Pick>();
            foreach (var offer in offers.OrderBy(o => o.UnitRoubles))
            {
                if (needed <= 0)
                    break;

                var count = Math.Min(needed, offer.Available);
                var held = wallet.GetValueOrDefault(offer.Currency);

                // Roubles may go below zero: the caller then reports the full amount that is needed
                if (offer.Currency != roubles)
                    count = Math.Min(count, offer.UnitPrice > 0 ? (int)Math.Floor(held / offer.UnitPrice) : 0);

                if (count <= 0)
                    continue;

                var pick = new Pick(offer, count);
                wallet[offer.Currency] = held - pick.Price;
                picks.Add(pick);
                needed -= count;
            }

            return picks;
        }
    }

    [Injectable(InjectionType.Singleton)]
    public class FleaBuyerService(
        HideoutTable hideoutTable,
        ProfileHelper profileHelper,
        RagfairController ragfairController,
        RagfairLevelService ragfairLevelService,
        PaymentHelper paymentHelper,
        InventoryHelper inventoryHelper,
        ItemHelper itemHelper,
        LocaleService localeService,
        ISptLogger<FleaBuyerService> logger)
    {
        private const string Roubles = "5449016a4bdc2d6f028b456f";
        private static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(5);

        private readonly ConcurrentDictionary<string, (DateTime Made, List<OfferRequest> Offers)> _plans = new();

        /// <summary>Works out what to buy and remembers it for the purchase request that follows</summary>
        public string MakePlan(PlanRequest request, MongoId sessionId)
        {
            _plans.TryRemove(sessionId.ToString(), out _);

            var pmc = profileHelper.GetPmcProfile(sessionId);
            var area = pmc?.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == request.AreaType);
            if (pmc is null || area is null)
                return Fail("Could not find this hideout module in your profile.");
            if (area.Constructing == true)
                return Fail("This module is already being built.");

            var dbArea = hideoutTable.Areas.FirstOrDefault(a => (int)a.Type == request.AreaType);
            Stage? stage = null;
            dbArea?.Stages?.TryGetValue(((area.Level ?? 0) + 1).ToString(), out stage);
            if (stage is null)
                return Fail("There is no further upgrade for this module.");

            var wallet = ReadWallet(pmc);
            var roublesHeld = wallet.GetValueOrDefault(Roubles);
            var chosen = new List<(Pick Pick, RagfairOffer Offer)>();
            var unavailable = new List<string>();
            var skippedFir = false;

            foreach (var requirement in stage.Requirements)
            {
                if (requirement.Type != "Item" || requirement.TemplateId.IsEmpty || paymentHelper.IsMoneyTpl(requirement.TemplateId))
                    continue;

                // Found in raid items are never bought, whatever the client asked for
                if (requirement.IsSpawnedInSession == true)
                {
                    skippedFir = true;
                    continue;
                }

                var tpl = requirement.TemplateId.ToString();
                var needed = Math.Min(request.Missing?.GetValueOrDefault(tpl) ?? 0, requirement.Count ?? 0);
                if (needed <= 0)
                    continue;

                var offers = FindOffers(requirement.TemplateId, sessionId, pmc);
                var picks = OfferPicker.Choose(offers.Select(o => o.Candidate), needed, Roubles, wallet);
                foreach (var pick in picks)
                    chosen.Add((pick, offers.First(o => o.Candidate == pick.Offer).Offer));

                var lacking = needed - picks.Sum(p => p.Count);
                if (lacking > 0)
                    unavailable.Add($"{NameOf(tpl)} x{lacking}");
            }

            if (chosen.Count == 0)
            {
                if (unavailable.Count > 0)
                    return Fail("Not on the flea market right now: " + string.Join(", ", unavailable));
                return Fail(skippedFir
                    ? "Nothing to buy. Found in raid items are not bought."
                    : "Nothing to buy.");
            }

            var roublesNeeded = chosen.Where(c => c.Pick.Offer.Currency == Roubles).Sum(c => c.Pick.Price);
            if (roublesNeeded > roublesHeld)
                return Fail($"Not enough roubles. Needed: {roublesNeeded:N0}, you have: {roublesHeld:N0}.");

            if (!inventoryHelper.CanPlaceItemsInInventory(sessionId, chosen.SelectMany(c => Stacks(c.Offer, c.Pick.Count))))
                return Fail("Not enough space in your stash.");

            _plans[sessionId.ToString()] = (DateTime.UtcNow, chosen.Select(c => new OfferRequest
            {
                Id = c.Pick.Offer.OfferId,
                Count = c.Pick.Count,
                // SPT accepts a currency id here and then takes the amount from the player's stacks itself
                Items = [new IdWithCount { Id = new MongoId(c.Pick.Offer.Currency), Count = c.Pick.Price }]
            }).ToList());

            var bought = string.Join(", ", chosen
                .GroupBy(c => c.Offer.Items![0].Template.ToString())
                .Select(g => $"{NameOf(g.Key)} x{g.Sum(c => c.Pick.Count)}"));
            var cost = string.Join(" + ", chosen
                .GroupBy(c => c.Pick.Offer.Currency)
                .Select(g => $"{g.Sum(c => c.Pick.Price):N0} {CurrencyName(g.Key)}"));

            var lines = chosen
                .GroupBy(c => (Tpl: c.Offer.Items![0].Template.ToString(), c.Pick.Offer.Currency))
                .Select(g => $"{NameOf(g.Key.Tpl)} x{g.Sum(c => c.Pick.Count)}: {g.Sum(c => c.Pick.Price):N0} {CurrencyName(g.Key.Currency)}");
            var question = $"Buy these items from the flea market?\n\n{string.Join("\n", lines)}\n\nTotal: {cost}";
            if (unavailable.Count > 0)
                question += "\n\nNot available: " + string.Join(", ", unavailable);
            if (skippedFir)
                question += "\n\nFound in raid items are not included.";

            return JsonSerializer.Serialize(new { ok = true, question, message = $"Bought {bought} for {cost}." });
        }

        /// <summary>The plan can be used once, and only shortly after it was made</summary>
        public List<OfferRequest>? TakePlan(MongoId sessionId)
        {
            var key = sessionId.ToString();
            if (!_plans.TryGetValue(key, out var plan))
                return null;

            // An expired plan stays, so that HasPlan reports that nothing was bought
            if (DateTime.UtcNow - plan.Made > PlanLifetime || !_plans.TryRemove(key, out plan))
                return null;

            logger.Info($"[HideoutFleaBuyer] Buying from {plan.Offers.Count} offer(s)");
            return plan.Offers;
        }

        /// <summary>Still true after a purchase if the client never sent it</summary>
        public bool HasPlan(MongoId sessionId) => _plans.ContainsKey(sessionId.ToString());

        private List<(Candidate Candidate, RagfairOffer Offer)> FindOffers(MongoId tpl, MongoId sessionId, PmcData pmc)
        {
            // The same search the flea screen makes, so quest locks, stock and limits are already applied
            var found = ragfairController.GetOffers(sessionId, new SearchRequestData
            {
                Page = 0,
                Limit = 1000,
                SortType = RagfairSort.PRICE,
                SortDirection = 0,
                Currency = 0,
                ConditionFrom = 100,
                ConditionTo = 100,
                RemoveBartering = true,
                OnlyFunctional = true,
                OfferOwnerType = OfferOwnerType.AnyOwnerType,
                HandbookId = tpl,
                BuildItems = new Dictionary<MongoId, double>(),
                BuildCount = 0
            }).Offers ?? [];

            var result = new List<(Candidate, RagfairOffer)>();
            foreach (var offer in found)
            {
                var root = offer.Items?.FirstOrDefault();
                var requirements = offer.Requirements?.ToList();

                // Packs can only be bought whole, so they are left out
                if (root is null || root.Template != tpl || offer.Locked == true || offer.SellInOnePiece == true
                    || offer.User.Id == sessionId || requirements?.Count != 1)
                    continue;

                var isTrader = offer.IsTraderOffer();
                if (isTrader
                        ? !pmc.ProfileMeetsTraderLoyaltyLevelToBuyOffer(offer)
                        : ragfairLevelService.IsLocked(offer.Items!, pmc.Info?.Level ?? 0, out _))
                    continue;

                var available = isTrader ? (int)Math.Min(root.Upd?.StackObjectsCount ?? 0, int.MaxValue) : offer.Quantity;
                if (offer.BuyRestrictionMax is { } max)
                    available = Math.Min(available, max - (offer.BuyRestrictionCurrent ?? 0));

                var price = requirements[0];
                if (available <= 0 || price.Count is not > 0 || !paymentHelper.IsMoneyTpl(price.TemplateId))
                    continue;

                result.Add((new Candidate(offer.Id.ToString(), price.TemplateId.ToString(), price.Count.Value,
                    offer.RequirementsCost ?? price.Count.Value, available), offer));
            }

            return result;
        }

        /// <summary>The stacks a purchase arrives as, to check that they fit</summary>
        private IEnumerable<List<Item>> Stacks(RagfairOffer offer, int count)
        {
            var stackSize = Math.Max(1, itemHelper.GetItem(offer.Items![0].Template).Value?.Properties?.StackMaxSize ?? 1);
            return Enumerable.Repeat(offer.Items!, (count + stackSize - 1) / stackSize);
        }

        private Dictionary<string, double> ReadWallet(PmcData pmc)
        {
            var wallet = new Dictionary<string, double>();
            foreach (var item in pmc.Inventory?.Items ?? [])
            {
                if (!paymentHelper.IsMoneyTpl(item.Template) || item.Upd?.PinLockState == PinLockState.Locked)
                    continue;

                var tpl = item.Template.ToString();
                wallet[tpl] = wallet.GetValueOrDefault(tpl) + (item.Upd?.StackObjectsCount ?? 1);
            }

            return wallet;
        }

        private string NameOf(string tpl) =>
            localeService.GetLocaleDb().TryGetValue(tpl + " ShortName", out var name) ? name : tpl;

        private static string CurrencyName(string tpl) => tpl switch
        {
            Roubles => "RUB",
            "5696686a4bdc2da3298b456a" => "USD",
            "569668774bdc2da2298b4568" => "EUR",
            _ => "other"
        };

        private static string Fail(string message) => JsonSerializer.Serialize(new { ok = false, message });
    }

    [Injectable(TypePriority = OnLoadOrder.Routers + 1)]
    public class FleaBuyerRouter(JsonUtil jsonUtil, FleaBuyerService service)
        : StaticRouter(jsonUtil, new RouteAction[]
        {
            new RouteAction<PlanRequest>(
                "/hideout-flea-buyer/plan",
                (url, info, sessionId, output, cancellationToken) => new ValueTask<string>(service.MakePlan(info, sessionId))),
            new RouteAction<EmptyRequestData>(
                "/hideout-flea-buyer/used",
                (url, info, sessionId, output, cancellationToken) =>
                    new ValueTask<string>(service.HasPlan(sessionId) ? "{\"used\":false}" : "{\"used\":true}"))
        });

    [Injectable(TypePriority = OnLoadOrder.Routers + 1)]
    public class PatchLoader(FleaBuyerService service) : IOnLoad
    {
        public Task OnLoadAsync(CancellationToken cancellationToken)
        {
            FleaPurchasePatch.Service = service;
            new Harmony("com.hideoutfleabuyer.server").Patch(
                AccessTools.Method(typeof(TradeController), nameof(TradeController.ConfirmRagfairTrading)),
                prefix: new HarmonyMethod(typeof(FleaPurchasePatch), nameof(FleaPurchasePatch.Prefix)));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The client sends a normal flea purchase with no offers in it, and this puts the planned ones in.
    /// SPT then buys them as if they had been clicked, and its answer updates the stash on screen.
    /// </summary>
    public static class FleaPurchasePatch
    {
        internal static FleaBuyerService? Service;

        public static void Prefix(ProcessRagfairTradeRequestData request, MongoId sessionID)
        {
            if (request.Offers is null or { Count: 0 })
                request.Offers = Service?.TakePlan(sessionID) ?? [];
        }
    }
}
