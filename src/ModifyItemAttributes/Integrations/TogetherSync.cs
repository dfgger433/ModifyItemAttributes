using System;
using System.Linq;
using System.Reflection;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModifyItemAttributes;

// The only network input is a host snapshot. It never contains paths or writes the client's files.
internal sealed class RoomState
{
    public const int Protocol = 4;
    public int Version = Protocol;
    public string Room;
    public long Revision;
    public ItemRow[] Items;
    public RecipeRow[] Recipes;
    public string[] Identities;

    internal static RoomState Capture(ItemCatalog items, RecipeCatalog recipes, string room, long revision)
    {
        recipes.FollowGameOrder();
        Check.Require(recipes.Entries.Count == global::Recipes.recipes.Count && recipes.Entries.Select((e, i) =>
            e.Target.index == i && ReferenceEquals(e.Target, global::Recipes.recipes[i])).All(b => b), "配方表正在变更");
        return new RoomState
        {
            Room = room, Revision = revision, Items = items.CaptureActive(),
            Recipes = recipes.Entries.Select(e => e.Snapshot()).ToArray(),
            Identities = recipes.Entries.Select(e => e.Identity).ToArray()
        };
    }

    internal void Apply(ItemCatalog items, RecipeCatalog recipes)
    {
        Check.Require(Version == Protocol && !string.IsNullOrEmpty(Room) && Revision > 0, "房主插件协议不匹配");
        var applyItems = items.PrepareRemote(Items);
        var applyRecipes = recipes.PrepareRemote(Recipes, Identities);
        // The CCL patch on Together.SendAttempt maps by recipe *content*. Refresh just its order
        // module after an edit, not the full CCL registration snapshot (which would re-inject items).
        var order = RecipeOrder.Prepare(Recipes);
        order();
        applyItems();
        applyRecipes();
    }
}

internal static class RecipeOrder
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly MethodInfo Key = typeof(RecipeRegistry).GetMethod("BuildRecipeKey", Static);
    private static readonly MethodInfo Apply = typeof(RecipeRegistry).GetMethod("ApplyNetworkSnapshot", Static);
    private static readonly MethodInfo ClearOrder = typeof(RecipeRegistry).GetMethod("ClearHostRecipeOrder", Static);

    internal static Action Prepare(RecipeRow[] rows)
    {
        Check.Require(Key != null && Apply != null && ClearOrder != null, "当前 CCL 不支持联机配方索引");
        var keys = new JArray();
        var mapped = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool duplicate = false;
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Disabled) { keys.Add(""); continue; }
            Enum.TryParse<Recipes.RecipeCategory>(rows[i].Category, true, out var category);
            var copy = new Recipe { category = category };
            rows[i].Prepare(copy, (_, _) => true, _ => true)();
            var key = (string)Key.Invoke(null, new object[] { copy });
            if (!mapped.Add(key)) duplicate = true;
            keys.Add(key);
        }
        // CCL collapses equal ingredient keys even when intelligence/category differ. Our list
        // is in verified host order, so use Together's actual indices in that case.
        if (duplicate) return Clear;
        var module = new JObject { ["order"] = keys };
        return () => Apply.Invoke(null, new object[] { module });
    }

    internal static void Clear() => ClearOrder?.Invoke(null, null);
}

internal sealed class TogetherSync
{
    private const string Channel = "local.modifyitemattributes.room.v1";
    private readonly Action<string> log;
    private readonly Action changed;
    private readonly Func<bool> clientRole, serverRole, connected;
    private readonly Func<JObject, Action<JToken>, bool> requestSnapshot;
    private readonly Func<JObject, bool> broadcast;
    private ItemCatalog items;
    private RecipeCatalog recipes;
    private string room;
    private long revision;
    private bool client, server, ready, waiting;
    private float nextRequest, publishAt;
    private int generation;
    private JObject cached;
    private RoomState backup;
    internal string Status { get; private set; }
    internal bool BlockCraft => clientRole() && (!ready || !client || !connected());
    internal static bool IsClient => MultiplayerApi.IsAvailable && MultiplayerApi.IsRunning && MultiplayerApi.IsClient;
    private static bool IsServer => MultiplayerApi.IsAvailable && MultiplayerApi.IsRunning && MultiplayerApi.IsServer;

    internal TogetherSync(Action<string> log, Action changed, Func<bool> clientRole = null, Func<bool> serverRole = null,
        Func<bool> connected = null, Func<JObject, Action<JToken>, bool> requestSnapshot = null, Func<JObject, bool> broadcast = null)
    {
        this.log = log;
        this.changed = changed;
        this.clientRole = clientRole ?? (() => IsClient);
        this.serverRole = serverRole ?? (() => IsServer);
        this.connected = connected ?? (() => MultiplayerApi.IsConnected);
        this.requestSnapshot = requestSnapshot ?? ((query, callback) => MultiplayerApi.RequestServer(Channel, query, callback, true));
        this.broadcast = broadcast ?? (header => MultiplayerApi.Broadcast(Channel, header, false, true));
    }

    internal void Register()
    {
        // Initial CCL join/replay is a signal; request only after the game tables and connection exist.
        MultiplayerApi.RegisterSyncModule(Channel, Header, _ => { if (clientRole()) Invalidate(); });
        MultiplayerApi.RegisterServerHandler(Channel, Reply);
        MultiplayerApi.RegisterClientHandler(Channel, ReceiveHint);
    }

    internal void ReceiveHint(JToken token)
    {
        if (!clientRole() || token is not JObject hint) return;
        if ((string)hint["room"] != room || (long?)hint["revision"] > revision) Invalidate();
    }

    private JObject Header() => new() { ["room"] = room, ["revision"] = revision, ["protocol"] = RoomState.Protocol };

    internal JToken Reply(JToken query)
    {
        if (!serverRole() || !server || recipes == null || query is not JObject request || (int?)request["protocol"] != RoomState.Protocol)
            return new JObject { ["error"] = "房主尚未就绪或协议不匹配" };
        if ((string)request["room"] == room && (long?)request["revision"] == revision) return Header();
        return cached ??= JObject.FromObject(RoomState.Capture(items, recipes, room, revision));
    }

    internal void Bind(ItemCatalog itemCatalog, RecipeCatalog recipeCatalog, bool remote)
    {
        generation++;
        items = itemCatalog;
        recipes = recipeCatalog;
        backup = null;
        waiting = ready = false;
        cached = null;
        client = remote;
        server = !remote && serverRole();
        room = server ? Guid.NewGuid().ToString("N") : null;
        revision = server ? 1 : 0;
        Status = remote ? "等待房主同步物品和配方，暂不可制作" : null;
        nextRequest = 0;
        publishAt = server ? .01f : 0;
    }

    private void Invalidate()
    {
        generation++;
        ready = waiting = false;
        Status = "正在同步房主配置，暂不可制作";
        nextRequest = 0;
    }

    internal void Modified(float now)
    {
        if (client) { Invalidate(); return; }
        if (!server) return;
        revision++;
        cached = null;
        publishAt = now + .25f;
    }

    internal void Restore()
    {
        generation++;
        if (backup != null && recipes != null)
        {
            try { backup.Apply(items, recipes); }
            catch (Exception ex) { log("恢复本地配置时将重读文件：" + ex.Message); }
        }
        if (client) RecipeOrder.Clear();
        backup = null;
        Status = null;
        ready = waiting = client = server = false;
        recipes = null;
    }

    internal bool Tick(float now)
    {
        if (recipes == null) return false;
        if (client != clientRole()) return true;
        if (!client)
        {
            if (server != serverRole()) Bind(items, recipes, false);
            if (server && publishAt > 0 && now >= publishAt)
            {
                publishAt = 0;
                if (!broadcast(Header())) log("广播失败，客户端将通过定期校验补取配置。");
            }
            return false;
        }
        if (!connected()) { if (ready || waiting) Invalidate(); return false; }
        if (now < nextRequest) return false;
        if (waiting) Fail("房主无响应，检查双方是否安装相同版本的物品编辑器和 CCL");
        var request = Header();
        if (!ready) request["revision"] = 0;
        int ticket = ++generation;
        waiting = true;
        nextRequest = now + 8;
        if (!requestSnapshot(request, token =>
            {
                if (ticket != generation || !clientRole() || !connected()) return;
                waiting = false;
                try
                {
                    var data = token as JObject;
                    Check.Require(data != null && data["error"] == null, (string)data?["error"] ?? "房主响应无效");
                    if (ready && (string)data["room"] == room && (long?)data["revision"] == revision &&
                        (int?)data["protocol"] == RoomState.Protocol) return;
                    Check.Require((int?)data["Version"] == RoomState.Protocol, "房主配置版本不兼容");
                    var state = data.ToObject<RoomState>(JsonSerializer.Create(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, MaxDepth = 24 }));
                    if (state.Room == room && state.Revision < revision) throw new InvalidOperationException("已丢弃过期的房主配置");
                    backup ??= RoomState.Capture(items, recipes, "local", 1);
                    state.Apply(items, recipes);
                    room = state.Room;
                    revision = state.Revision;
                    ready = true;
                    Status = null;
                    changed();
                    log($"房主配置已同步 v{revision}：{state.Items.Length} 件物品、{state.Recipes.Length} 条配方。");
                }
                catch (Exception ex) { Fail(ex.Message); }
            })) Fail("CCL 同步通道未就绪");
        return false;
    }

    private void Fail(string reason)
    {
        waiting = ready = false;
        Status = "联机配置未同步，已暂停制作：" + reason;
        log(Status);
    }
}
