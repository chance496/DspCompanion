using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    [BepInPlugin(Id, "DSP Companion", "1.2.9")]
    [DefaultExecutionOrder(10000)]
    public sealed class CompanionPlugin : BaseUnityPlugin
    {
        private const string Id = "local.dsp.companion";
        private static CompanionPlugin instance;
        private Harmony harmony;
        private ConfigEntry<KeyCode> key;
        private ConfigEntry<bool> support, diagnostics, oreTrips, showActivity;
        private CompanionDiagnostics monitor;
        private Companion npc;
        private bool open, editing;
        private Rect panel;
        private Font font;
        private GUISkin skin;
        private Texture2D background;
        private GUIStyle accent, detail, status, selected, activityStyle;
        private readonly GUIContent activity = new GUIContent();
        private float nextActivity, activityWidth;
        private float retryActivity;
        private bool activityFailed;
        private Vector2 listScroll, pageScroll;
        private string search = "", rate = "60", amount = "100", message = "";
        private int tab, mode;
        private Action pending;
        private static readonly string[] Tabs = { "스피어 완공", "공장 건설", "기술 연구", "물품 확보" };
        private static readonly string[] Modes = { "생산망 연결", "라인만 건설", "한 상자 비축" };
        private sealed class Choice
        {
            internal int Id, Product;
            internal string Label;
        }
        private readonly List<Choice> choices = new List<Choice>();
        private Choice[] filtered = new Choice[0];
        private Choice choice;

        private void Awake()
        {
            instance = this;
            key = Config.Bind("Controls","CompanionKey",KeyCode.F7,"Open companion orders");
            support = Config.Bind("Companion","SupportMode",true,"Assist local power grids and production lines during autonomous work.");
            showActivity = Config.Bind("Companion","ShowActivity",true,"Show the companion's current action above its mecha.");
            CompanionTransit.Enabled=Config.Bind("Companion","IgnoreBodyCollisions",true,
                "The companion body can pass through obstacles and cross water. Building and player collisions remain active.").Value;
            oreTrips = Config.Bind("Companion","OreTrips",false,"Allow simulated titanium and silicon mining trips using the companion's equipment, energy and real ore deposits in this star system.");
            diagnostics = Config.Bind("Companion","LocalDiagnostics",true,"Record anonymous task events and stalls locally. No uploads.");
            harmony = new Harmony(Id);
            CampaignSave.Install(harmony, CaptureSession, OnWorldLoaded);
            Companion.Install(harmony);
            harmony.PatchAll(typeof(WorkerTick));
            harmony.PatchAll(typeof(Leave));
            harmony.PatchAll(typeof(WorldEnd));
            harmony.PatchAll(typeof(InputGuard));
            harmony.PatchAll(typeof(StationFeed.OutputHook));
            harmony.PatchAll(typeof(RemoteTerrain.RawPatch));
            Logger.LogInfo("DSP Companion ready. " + key.Value + " opens companion orders.");
        }

        private void OnDestroy()
        {
            ClearWorld();
            ConstructionRecovery.Uninstall();
            if (harmony != null) harmony.UnpatchSelf();
            if (skin != null) Destroy(skin);
            if (background != null) Destroy(background);
            if (font != null) Destroy(font);
            instance = null;
        }

        private byte[] CaptureSession(GameData game)
        {
            return npc != null && npc.World == game ? npc.Capture() : null;
        }

        private void ClearWorld()
        {
            monitor = null;
            var previous = npc;
            npc = null;
            pending = null;
            open = editing = false;
            search = message = "";
            retryActivity = nextActivity = activityWidth = 0;
            if (activity != null) activity.text = "";
            activityFailed = false;
            tab = mode = 0;
            choice = null;
            choices.Clear();
            filtered = new Choice[0];
            if (previous != null) previous.Unload(false);
        }

        private void OnWorldLoaded(GameData game, byte[] record)
        {
            ClearWorld();
            var restored = Companion.Read(game, ref record);
            // A non-companion sidecar belongs to the separate player plugin.
            ConstructionRecovery.Loaded(game, restored == null ? null : record);
            npc = restored;
        }

        [HarmonyPatch(typeof(Player),"GameTick")]
        private static class WorkerTick
        {
            private static void Postfix(Player __instance, long time)
            {
                var plugin = instance;
                var worker = plugin == null ? null : plugin.npc;
                if (worker == null || __instance != GameMain.mainPlayer || GameMain.isPaused) return;
                try
                {
                    if (!plugin.diagnostics.Value) plugin.monitor = null;
                    else if (plugin.monitor == null) plugin.monitor = new CompanionDiagnostics(System.IO.Path.Combine(Paths.ConfigPath, "DspCompanion"));
                    worker.Support.Enabled = plugin.support.Value;
                    CompanionOre.Enabled = plugin.oreTrips.Value;
                    worker.Tick(time);
                    if (plugin.monitor != null) plugin.monitor.Sample(worker,time);
                    else worker.Support.Event = null;
                }
                catch (Exception error)
                {
                    if (plugin.monitor != null) plugin.monitor.Record(time,worker,"error-"+error.GetType().Name,0);
                    plugin.Logger.LogWarning(error);
                    worker.SetRunning(false, error is InvalidOperationException ? error.Message :
                        "동료 작업 중 오류가 발생했습니다. " + error.GetType().Name + " · BepInEx 로그를 확인하세요.");
                }
            }
        }

        [HarmonyPatch(typeof(GameData),"LeavePlanet")]
        private static class Leave
        {
            private static void Prefix(GameData __instance)
            {
                if (instance != null && instance.npc != null && instance.npc.World == __instance)
                    instance.npc.LeavePlanet();
            }
        }

        [HarmonyPatch(typeof(GameData),"Destroy")]
        private static class WorldEnd
        {
            private static void Prefix(GameData __instance)
            {
                if (instance != null && (instance.npc == null || instance.npc.World == __instance))
                    instance.ClearWorld();
            }
        }

        private void Summon()
        {
            var game = GameMain.data;
            var player = GameMain.mainPlayer;
            var planet = GameMain.localPlanet;
            if (game == null || game.guideRunning || planet == null || !planet.loaded || !planet.factoryLoaded ||
                planet.type == EPlanetType.Gas || player == null || !player.isAlive || player.planetData != planet ||
                player.movementState != EMovementState.Walk || !player.controller.actionWalk.isGrounded)
                throw new InvalidOperationException("착륙 안내가 끝난 뒤 고체 행성의 지상에서 동료를 부르세요.");
            Vector3 stand;
            if (!Companion.TryStand(planet, player.position, SurfaceGround.TryWalkPoint, out stand))
                throw new InvalidOperationException("주변에 동료가 설 자리가 없습니다. 빈 땅으로 이동하세요.");
            var created = new Companion(game,planet.id,stand);
            created.SetRunning(false,"목표를 선택하고 아래에서 지시하세요.");
            created.Materialize();
            npc = created;
        }

        private void Update()
        {
            if (npc != null && npc.Body != null && !npc.Offscreen) npc.Body.mechaArmorModel._Update();
            if (!GameMain.isRunning || GameMain.data == null || GameMain.instance == null ||
                GameMain.instance.isMenuDemo || VFInput.inFullscreenGUI) return;
            if (pending != null)
            {
                var command = pending;
                pending = null;
                message = "";
                try { command(); }
                catch (Exception error) { Logger.LogWarning(error); message = error.Message; }
            }
            if (Input.GetKeyDown(key.Value) && (open || !VFInput.inputing))
            {
                open = !open;
                editing = false;
                if (open)
                {
                    panel = new Rect(24,68,Math.Min(500,Screen.width - 48),Math.Min(620,Screen.height - 96));
                    Refresh();
                }
            }
        }

        // PlayerEffect also drives the human camera and world effects. Keep that
        // behaviour disabled on the second player and only drive its own nozzles.
        private static void UpdateThrusters(Player worker,bool running)
        {
            var effect=worker.effect;
            if(effect==null || effect.backEngineEffect==null) return;
            bool flying=running && worker.movementState==EMovementState.Fly && worker.gameObject.activeInHierarchy;
            foreach(var plume in effect.backEngineEffect)
            {
                if(plume==null || !plume.transform.IsChildOf(worker.transform)) continue;
                if(flying && !plume.isPlaying) plume.Play();
                else if(!flying && plume.isPlaying) plume.Stop();
            }
            if(!flying || effect.backEngineFlameRenderer==null) return;
            foreach(var nozzle in effect.backEngineFlameRenderer)
                if(nozzle!=null && nozzle.transform.IsChildOf(worker.transform)) nozzle.lengthScale=-3.5f;
        }

        private void LateUpdate()
        {
            if (npc != null && npc.Body != null && !npc.Offscreen)
            {
                npc.Body.mechaArmorModel._LateUpdate();
                UpdateThrusters(npc.Body,npc.Running);
            }
            if (npc == null || !npc.Running || npc.Body == null || !(npc.SphereOrder || oreTrips.Value) ||
                !GameMain.isRunning || GameMain.isPaused || GameMain.data != npc.World) return;
            try { CompanionOre.Receive(npc.Body); }
            catch (Exception error)
            {
                Logger.LogWarning(error);
                npc.SetRunning(false,"광석 입고 중단 · BepInEx 로그를 확인하세요.");
            }
        }

        private void Refresh()
        {
            choices.Clear();
            var history = GameMain.history;
            if (tab == (int)CompanionGoal.Factory)
            {
                var recipes = new LayoutPlanner(history).GetRecipes(history).ToList();
                foreach (int starter in new[] { 1101,1201 })
                {
                    var recipe = starter == 1101 ? LDB.recipes.dataArray.FirstOrDefault(r => r != null &&
                        r.Type == ERecipeType.Smelt && r.Results != null && r.Results.Length == 1 &&
                        r.Results[0] == starter) : LDB.items.Select(starter).maincraft;
                    if (recipe != null && !recipes.Contains(recipe)) recipes.Add(recipe);
                }
                foreach (var recipe in recipes)
                    foreach (int output in recipe.Results.Distinct())
                    {
                        string name = LayoutPlanner.ItemName(output);
                        choices.Add(new Choice { Id = recipe.ID, Product = output,
                            Label = name == recipe.name ? name : name + " · " + recipe.name });
                    }
            }
            else if (tab == (int)CompanionGoal.Research)
            {
                foreach (var tech in LDB.techs.dataArray)
                    if (tech != null && !tech.IsObsolete && !tech.IsHiddenTech && !history.TechUnlocked(tech.ID))
                        choices.Add(new Choice { Id = tech.ID, Label = tech.name });
            }
            else if (tab == (int)CompanionGoal.Supply)
            {
                foreach (var item in LDB.items.dataArray)
                    if (item != null && item.StackSize > 0 && history.ItemUnlocked(item.ID))
                        choices.Add(new Choice { Id = item.ID, Label = item.name });
            }
            Filter();
        }

        private void Filter()
        {
            string word = search.Trim();
            filtered = choices.Where(c => string.IsNullOrEmpty(word) || (c.Label ?? "").IndexOf(word,
                StringComparison.CurrentCultureIgnoreCase) >= 0 || c.Id.ToString() == word || c.Product.ToString() == word).ToArray();
            choice = filtered.FirstOrDefault(c => choice != null && c.Id == choice.Id && c.Product == choice.Product)
                ?? filtered.FirstOrDefault();
            listScroll = Vector2.zero;
        }

        private void Issue()
        {
            var goal = (CompanionGoal)tab;
            if (goal != CompanionGoal.Automatic && choice == null)
                throw new InvalidOperationException("목록에서 목표를 선택하세요.");
            var planet = GameMain.localPlanet;
            if (npc == null || npc.Body == null || planet == null || npc.Body.planetData != planet || !planet.factoryLoaded)
                throw new InvalidOperationException("동료가 합류한 뒤 목표를 지정하세요.");
            int target = choice == null ? 0 : choice.Id, count = 0;
            ProductionOrder order = null;
            if (goal == CompanionGoal.Factory)
            {
                double perMinute;
                if (!double.TryParse(rate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out perMinute) ||
                    !(perMinute >= 0.01 && perMinute <= 100000))
                    throw new InvalidOperationException("분당 목표량은 0.01~100,000 사이로 입력하세요.");
                if (mode == 2 && !GameMain.history.ItemUnlocked(2101))
                    throw new InvalidOperationException("한 상자 비축에는 소형 보관함 연구가 필요합니다.");
                order = new ProductionOrder { Planet = planet.id, Landing = npc.Body.position.normalized,
                    Recipe = target, Product = choice.Product, Rate = perMinute, Kind = mode == 0 ? ProductionOrderKind.Chain :
                        mode == 1 ? ProductionOrderKind.Layout : ProductionOrderKind.Stockpile };
            }
            if (goal == CompanionGoal.Supply && (!int.TryParse(amount, out count) || count <= 0 || count > 100000))
                throw new InvalidOperationException("목표 보유량은 1~100,000 사이의 정수로 입력하세요.");
            if (goal == CompanionGoal.Research && GameMain.history.TechUnlocked(target))
                throw new InvalidOperationException("이미 연구한 기술입니다. 목록을 새로 고치세요.");
            npc.Assign(goal, target, count, order);
        }

        private string GoalLabel()
        {
            if (npc.Goal == CompanionGoal.Research)
            {
                var tech = LDB.techs.Select(npc.Target);
                return "연구 · " + (tech == null ? "기술 확인 필요" : tech.name);
            }
            if (npc.Goal == CompanionGoal.Factory)
            {
                var order = ConstructionRecovery.GetOrder(npc.World);
                if (order == null) return "생산 목표 확인 필요";
                var planet = npc.World.galaxy.PlanetById(order.Planet);
                return (planet == null ? "" : planet.displayName + " · ") + LayoutPlanner.ItemName(order.Product) +
                    " " + order.Rate.ToString("0.##") + "/분 · " + Modes[order.Kind == ProductionOrderKind.Chain ? 0 :
                    order.Kind == ProductionOrderKind.Layout ? 1 : 2];
            }
            if (npc.Goal == CompanionGoal.Supply)
                return LayoutPlanner.ItemName(npc.Target) + " · " + (npc.Body == null ? "" :
                    npc.Body.package.GetItemCount(npc.Target) + " / ") + npc.Quantity + "개 확보";
            return npc.SphereOrder ? "다이슨 스피어 한 겹 완공 및 발전" : "이전 자율 목표 · 임무 연구 우선";
        }

        private void CreateSkin()
        {
            skin = Instantiate(GUI.skin);
            font = Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "Arial" }, 15);
            skin.font = font;
            background = new Texture2D(1,1);
            background.SetPixel(0,0,new Color(0.045f,0.092f,0.135f,0.985f));
            background.Apply();
            skin.window.normal.background = skin.window.onNormal.background = background;
            skin.window.padding = new RectOffset(16,16,12,14);
            skin.window.border = new RectOffset();
            skin.button.fontSize = skin.textField.fontSize = skin.label.fontSize = skin.toggle.fontSize = 14;
            skin.textField.padding = new RectOffset(8,8,4,4);
            accent = new GUIStyle(skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, wordWrap = true };
            accent.normal.textColor = new Color(0.47f,0.93f,1f);
            detail = new GUIStyle(skin.label) { wordWrap = true };
            detail.normal.textColor = new Color(0.77f,0.85f,0.9f);
            status = new GUIStyle(skin.box) { wordWrap = true, alignment = TextAnchor.MiddleLeft, fontSize = 14,
                padding = new RectOffset(10,10,7,7) };
            selected = new GUIStyle(skin.button) { fontStyle = FontStyle.Bold };
            selected.normal.textColor = accent.normal.textColor;
            activityStyle = new GUIStyle(skin.label) { font = font, fontSize = 14, fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter, richText = false, wordWrap = false, padding = new RectOffset(4,0,0,0) };
            activityStyle.normal.textColor = new Color(0.80f,1f,0.88f);
            activityStyle.hover.textColor = activityStyle.normal.textColor;
        }

        private void RefreshActivity()
        {
            float now = Time.unscaledTime;
            if (now < nextActivity && activityWidth > 0) return;
            nextActivity = now + 0.2f;
            string text = CompanionActivity.Current(npc);
            if (activity.text == text && activityWidth > 0) return;
            activity.text = text;
            activityWidth = Mathf.Ceil(activityStyle.CalcSize(activity).x) + 20;
        }

        // A repaint-only label. It never creates a window, consumes mouse
        // events or changes the player's target under the pointer.
        private void DrawActivity()
        {
            if (open) RefreshActivity();
            var body = npc.Body;
            var human = GameMain.mainPlayer;
            var root = UIRoot.instance;
            var ui = root != null ? root.uiGame : null;
            if (ui == null || ui.hideAllUI0 || ui.hideAllUI1 ||
                UIGame.viewMode != EViewMode.Normal && UIGame.viewMode != EViewMode.Build ||
                human == null || !human.isAlive || human.sailing || GameMain.localPlanet == null ||
                body.planetData != GameMain.localPlanet || human.planetData != body.planetData) return;
            var camera = GameCamera.main;
            var model = body.transform;
            if (model == null || camera == null || !model.gameObject.activeInHierarchy) return;
            Vector3 up = model.up, basePoint = model.position;
            Vector3 screen = camera.WorldToScreenPoint(basePoint + up * 4.4f);
            float horizon = Vector3.Dot(camera.transform.position - basePoint, up);
            if (screen.z <= 0 || horizon <= -0.5f) return;
            if (!open) RefreshActivity();
            Rect box;
            if (!CompanionActivity.TryLayout(screen,horizon,Screen.width,Screen.height,activityWidth,out box))
            {
                // In a close-up the top of the model can leave the screen
                // while the torso is still visible. Anchor to it in that case.
                screen = camera.WorldToScreenPoint(basePoint + up * 2f);
                if (!CompanionActivity.TryLayout(screen,horizon,Screen.width,Screen.height,activityWidth,out box)) return;
            }
            if (open && panel.Overlaps(box)) return;
            Color previous = GUI.color;
            try
            {
                GUI.color = new Color(0.02f,0.11f,0.105f,0.90f);
                GUI.DrawTexture(box,Texture2D.whiteTexture);
                GUI.color = npc.Running ? new Color(0.17f,0.96f,0.55f) : new Color(0.73f,0.82f,0.83f);
                GUI.DrawTexture(new Rect(box.x,box.y,3,box.height),Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(box,activity,activityStyle);
            }
            finally { GUI.color = previous; }
        }

        private void OnGUI()
        {
            if (!GameMain.isRunning || VFInput.inFullscreenGUI) return;
            bool caption = npc != null && npc.Body != null && !npc.Offscreen && showActivity.Value &&
                Event.current.type == EventType.Repaint && Time.unscaledTime >= retryActivity;
            if (!open && !caption) return;
            if (skin == null) CreateSkin();
            var previous = GUI.skin;
            int depth = GUI.depth;
            try
            {
                GUI.skin = skin;
                GUI.depth = -100;
                if (caption)
                {
                    try { DrawActivity(); activityFailed = false; }
                    catch (Exception error)
                    {
                        if (!activityFailed) Logger.LogWarning("Companion label temporarily unavailable. " + error);
                        activityFailed = true;
                        retryActivity = Time.unscaledTime + 2f;
                        activityWidth = 0;
                    }
                }
                if (!open) return;
                panel.width = Math.Min(500, Screen.width - 48);
                panel.height = Math.Min(npc == null ? 248 : 620, Screen.height - 96);
                panel.x = Mathf.Clamp(panel.x,0,Screen.width - panel.width);
                panel.y = Mathf.Clamp(panel.y,0,Screen.height - panel.height);
                panel = GUI.Window(702907,panel,Draw,"");
            }
            finally { GUI.skin = previous; GUI.depth = depth; }
        }

        private void Draw(int id)
        {
            GUI.DrawTexture(new Rect(0,0,panel.width,panel.height),background);
            GUILayout.BeginHorizontal();
            GUILayout.Label("동료 이카루스  v" + Info.Metadata.Version,accent);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("닫기",GUILayout.Width(64),GUILayout.Height(26))) open = false;
            GUILayout.EndHorizontal();
            pageScroll = GUILayout.BeginScrollView(pageScroll);
            if (npc == null)
            {
                GUILayout.Space(12);
                GUILayout.Label("동료는 전용 인벤토리와 에너지를 사용합니다. 스피어 완공을 지시하면 플레이어가 떠나도 이 행성에서 계속 일합니다.",detail);
                GUILayout.Space(12);
                if (GUILayout.Button("동료 부르기",GUILayout.Height(38))) pending = Summon;
            }
            else
            {
                GUILayout.Label((npc.Finished ? "완료" : npc.Running ? "진행 중" : "대기") + "   " + GoalLabel(),accent);
                if (!string.IsNullOrEmpty(npc.RevampStatus)) GUILayout.Label(npc.RevampStatus,status);
                if (npc.Offscreen)
                {
                    var home=npc.World.galaxy.PlanetById(npc.Planet);
                    GUILayout.Label("독립 작업 행성   "+(home==null ? npc.Planet.ToString() : home.displayName),detail);
                }
                if (npc.Body != null && !npc.Offscreen && showActivity.Value)
                    GUILayout.Label("현재 작업   " + (activityFailed || string.IsNullOrEmpty(activity.text) ? "확인 중" : activity.text),detail);
                GUILayout.Label(npc.Body == null && !npc.Offscreen ? "고체 행성에 착륙하면 주변의 빈 땅에 합류합니다." : npc.Status,status);
                if (npc.MatrixStatus != null) GUILayout.Label(npc.MatrixStatus,accent);
                if (npc.Body != null)
                {
                    var bag = npc.Body.package;
                    int used = 0;
                    for (int i=0;i<bag.size;i++) if (bag.grids[i].count > 0) used++;
                    GUILayout.Label("동료 인벤토리   " + used + " / " + bag.size + "칸 사용",detail);
                    GUILayout.Label(Companion.FuelStatus(npc.Body.mecha.reactorStorage),detail);
                }
                if (npc.SkippedOverlap) GUILayout.Label("이전 버전에서 설비가 겹친 작업은 건너뛰었습니다.",detail);
                GUILayout.BeginHorizontal();
                if (!npc.Finished && GUILayout.Button(npc.Running ? "일시 정지" : "재개",GUILayout.Width(100),GUILayout.Height(26)))
                    pending = () => npc.SetRunning(!npc.Running,npc.Running ? "작업을 일시 정지했습니다." : "작업을 재개합니다.");
                npc.RemoteFinish = GUILayout.Toggle(npc.RemoteFinish, "다른 행성의 동료 설비 원격 완공");
                GUILayout.EndHorizontal();
                bool assist = GUILayout.Toggle(support.Value,"지원 모드 · 전력 확충 및 부족한 라인에 원료 추가 연결");
                if (assist != support.Value) support.Value = assist;
                bool caption = GUILayout.Toggle(showActivity.Value,"동료 머리 위에 현재 작업 표시");
                if (caption != showActivity.Value)
                {
                    showActivity.Value = caption;
                    activityFailed = false;
                    retryActivity = 0;
                    nextActivity = 0;
                }
                bool trips = GUILayout.Toggle(oreTrips.Value,"개별 지시와 이전 목표에서 모의 광석 원정 허용");
                if (trips != oreTrips.Value) oreTrips.Value = trips;
                if (trips) GUILayout.Label("동료의 채굴기·추진기로 왕복을 모사합니다. 기체 에너지와 다른 행성의 실제 광맥을 소모합니다.",detail);
                if (assist)
                    GUILayout.Label(npc.Goal == CompanionGoal.Automatic && npc.Running
                        ? npc.Support.Note ?? "자율 진행 중 현재 행성의 전력망과 제련·조립 라인을 점검합니다."
                        : "자율 진행을 시작하면 지원합니다. 직접 내린 명령은 우선합니다.",detail);
                if (npc.RemoteFinish)
                {
                    npc.RemoteError = null;
                    GUILayout.Label("이미 자재를 낸 설비만 · 이번 실행에서 " + npc.RemoteCompleted + "개 완공",detail);
                }
                else if (npc.RemoteError != null) GUILayout.Label(npc.RemoteError,detail);
                GUILayout.Space(10);
                GUILayout.BeginHorizontal();
                for (int i=0;i<Tabs.Length;i++)
                    if (GUILayout.Button(Tabs[i],i==tab ? selected : skin.button,GUILayout.Height(32)))
                    {
                        tab=i; search=message=""; choice=null; GUI.FocusControl(null); Refresh();
                    }
                GUILayout.EndHorizontal();
                if (tab == 0)
                    GUILayout.Label("동료가 직접 연구와 생산을 진행합니다. 다른 행성에 광산과 물류기지를 건설하고 다이슨 스피어 한 겹을 완공합니다.",detail);
                else DrawTargets();
                GUI.enabled = npc.Body != null && !npc.Offscreen && (tab == 0 || choice != null);
                if (GUILayout.Button(tab==0 ? "스피어 완공 지시 · 원격 기지 건설 포함" : "선택한 목표 지시",GUILayout.Height(36)))
                { GUI.FocusControl(null); pending = Issue; }
                GUI.enabled = true;
                GUILayout.Label(npc.Offscreen ? "작업 행성에서 새 목표를 지정할 수 있습니다." : "새 지시는 기존 목표를 교체합니다. 이미 착공한 작업은 먼저 확인합니다.",detail);
            }
            if (message.Length != 0) GUILayout.Label(message,status);
            GUILayout.EndScrollView();
            string focus = GUI.GetNameOfFocusedControl();
            editing = focus == "companion-search" || focus == "companion-rate" || focus == "companion-amount";
            GUI.DragWindow(new Rect(0,0,panel.width-100,39));
        }

        private void DrawTargets()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("검색",GUILayout.Width(42));
            GUI.SetNextControlName("companion-search");
            string query = GUILayout.TextField(search,48,GUILayout.Height(26));
            if (search != query) { search=query; Filter(); }
            if (GUILayout.Button("새로 고침",GUILayout.Width(84),GUILayout.Height(26))) Refresh();
            GUILayout.EndHorizontal();
            listScroll = GUILayout.BeginScrollView(listScroll,GUILayout.Height(144));
            if (filtered.Length==0) GUILayout.Label("조건에 맞는 목표가 없습니다.",detail);
            foreach (var row in filtered)
                if (GUILayout.Button(row.Label,row==choice ? selected : skin.button,GUILayout.Height(26))) choice = row;
            GUILayout.EndScrollView();
            if (choice != null) GUILayout.Label("선택   " + choice.Label,accent);
            if (tab == 1)
            {
                GUILayout.BeginHorizontal();
                for (int i=0;i<Modes.Length;i++)
                    if (GUILayout.Button(Modes[i],mode==i ? selected : skin.button,GUILayout.Height(28))) mode=i;
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("분당 생산 목표",GUILayout.Width(132));
                GUI.SetNextControlName("companion-rate");
                rate = GUILayout.TextField(rate,10,GUILayout.Width(90));
                GUILayout.Label("개 / 분");
                GUILayout.EndHorizontal();
                GUILayout.Label("지시한 행성에 짓습니다. 자리를 비우면 복귀 후 이어 짓습니다.",detail);
            }
            else if (tab == 2) GUILayout.Label("공유 연구 대기열에 필요한 선행 기술부터 진행합니다.",detail);
            else
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("동료 목표 보유량",GUILayout.Width(144));
                GUI.SetNextControlName("companion-amount");
                amount=GUILayout.TextField(amount,6,GUILayout.Width(90));
                GUILayout.Label("개");
                GUILayout.EndHorizontal();
            }
        }

        [HarmonyPatch(typeof(VFInput),"OnUpdate")]
        private static class InputGuard
        {
            private static void Prefix(out bool __state)
            {
                __state = instance != null && instance.open && instance.editing && !VFInput.inFullscreenGUI &&
                    !VFInput.inputing && GameMain.isRunning;
                if (__state) VFInput.inputing = true;
            }
            private static void Postfix(bool __state)
            {
                if (__state) VFInput.inputing = false;
                var plugin = instance;
                if (plugin == null || !plugin.open || VFInput.inFullscreenGUI || !GameMain.isRunning) return;
                var mouse = Input.mousePosition;
                if (plugin.panel.Contains(new Vector2(mouse.x,Screen.height-mouse.y)))
                {
                    VFInput.onGUI = VFInput.onGUIOperate = true;
                    VFInput.UseMouseLeft();
                    VFInput.UseMouseRight();
                }
                if (Input.GetKeyDown(KeyCode.Escape)) { VFInput.UseEscape(); plugin.open=false; }
            }
        }
    }
}
