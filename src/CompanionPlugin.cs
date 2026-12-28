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
    [BepInPlugin(Id, "DSP Companion", "1.3.0")]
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
        private ConfigEntry<float> panelX,panelY;
        private bool savePosition;
        private readonly float[] togetherRows=new float[4];
        private float sharedHeight,missingHeight,locationHeight;
        private Font font;
        private GUISkin skin;
        private Texture2D background;
        private GUIStyle accent, detail, status, selected, activityStyle;
        private readonly GUIContent activity = new GUIContent();
        private float nextActivity, activityWidth;
        private ConfigEntry<CompanionVoice.Amount> chatter;
        private enum Marker { Off, Far, Always }
        private ConfigEntry<Marker> marker;
        private Marker beforeMark=Marker.Far;
        private ConfigEntry<string> companionName;
        private string nameEdit;
        private static readonly string[] MarkLabels={"안 함","멀리 있을 때","항상"};
        private static string NameText { get { return CompanionLines.Name; } }
        private static string CleanName(string value)
        {
            string clean=(value ?? "").Replace("<","").Replace(">","").Replace("\n","").Replace("\r","").Trim();
            if(clean.Length>12) clean=clean.Substring(0,char.IsHighSurrogate(clean[11]) ? 11 : 12).Trim();
            return clean.Length==0 ? "이카루스" : clean;
        }
        private void ReadName()
        {
            CompanionLines.Name=CleanName(companionName.Value);
            nameEdit=NameText;
            if(companionName.Value!=NameText) companionName.Value=NameText;
            nextActivity=0;
        }
        private void SwitchMarker()
        {
            if(marker.Value==Marker.Always) marker.Value=beforeMark;
            else { beforeMark=marker.Value; marker.Value=Marker.Always; }
            nextActivity=0;
        }
        private ConfigEntry<bool> showBubble,showRadio,developer;
        private readonly CompanionVoice voice=new CompanionVoice();
        private int page,need,remaining,conversationCount,togetherCount,progress,steps;
        private bool summoned,canGive,headVisible,dirty,refreshList;
        private float nextVoice,contentHeight;
        private readonly GUIContent state=new GUIContent(),location=new GUIContent(),goal=new GUIContent(),
            missing=new GUIContent(),percent=new GUIContent(),nowText=new GUIContent(),bubble=new GUIContent(),
            raw=new GUIContent(),notice=new GUIContent();
        private readonly GUIContent[] conversation=Rows(6),together=Rows(4),feed=Rows(3);
        private readonly float[] feedAt=new float[3];
        private readonly bool[] radio=new bool[3];
        private readonly float[] radioHistory={-100,-100,-100};
        private readonly Dictionary<string,GUIContent> captions=new Dictionary<string,GUIContent>();
        private GUIStyle answerStyle,answerOn,titleSmall,card,large,muted,amber,chip,balloon;
        private Texture2D inset,button,highlight,tail;
        private string bubbleLine;
        private readonly GUIContent measureWord=new GUIContent();
        private string WrapBubble(string text,float width)
        {
            string rows="",row="";
            foreach(string word in text.Split(' '))
            {
                measureWord.text=row.Length==0 ? word : row+" "+word;
                if(row.Length>0 && balloon.CalcSize(measureWord).x>width-4)
                { rows+=row+"\n"; row=word; }
                else row=measureWord.text;
            }
            return rows+row;
        }
        private float bubbleWidth,bubbleHeight,rawHeight,chatHeight,goalHeight,nowHeight,noticeHeight;
        private readonly float[] chatRows=new float[6],feedRows=new float[3];
        private readonly Color green=new Color(.19f,.80f,.33f);
        private static readonly string[] Topics={"what","need","where","factory","power","progress","thanks","rest","go","joke","time","help","come","follow","work","inspect"};
        private static readonly string[] TopicLabels={"뭐 해?","뭐 필요해?","어디야?","공장","전력","진도","고마워","좀 쉬어","다시 하자","재밌는 얘기 해 봐","얼마나 했지?","나는 뭐 하면 돼?","이리 와 줘","따라와 줘","하던 일 계속해","공장 점검해 줘"};
        private static readonly string[] Levels={"끄기","조금","보통","많이"};
        private static readonly string[] Stages={"전력","파랑","빨강","노랑","보라","초록","발사","완공"};
        private static readonly string[] Compass={"북","북동","동","남동","남","남서","서","북서"};
        private static float Scale { get { return Mathf.Clamp(Screen.height/1080f,.85f,2.4f); } }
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
            internal readonly GUIContent Caption=new GUIContent();
        }
        private readonly List<Choice> choices = new List<Choice>();
        private Choice[] filtered = new Choice[0];
        private Choice choice;

        private void Awake()
        {
            instance = this;
            PlayerStock.SlotLimit=OriginalLimit;
            BindTaking();
            voice.CanDo=CanDo;
            voice.Pending=action=>npc!=null && npc.Quoting(action);
            companionName=Config.Bind("Companion","Name","이카루스","동료 이름");
            // The first builds stored "동료" as their default: replace it once, a name chosen later stays.
            var renamed=Config.Bind("Companion","NameDefault",0,"기본 이름을 바꾼 기록입니다. 고칠 필요가 없습니다.");
            if(renamed.Value<1) { if(companionName.Value=="동료") companionName.Value="이카루스"; renamed.Value=1; }
            companionName.SettingChanged+=(sender,args)=>ReadName();
            ReadName();
            marker=Config.Bind("Companion","Marker",Marker.Far,"동료 위치 표시");
            panelX=Config.Bind("Companion","PanelX",-1f,"Panel left in scaled pixels.");
            panelY=Config.Bind("Companion","PanelY",-1f,"Panel top in scaled pixels.");
            useGUILayout=false;
            chatter=Config.Bind("Companion","Chatter",CompanionVoice.Amount.Normal,"How often the companion speaks.");
            showBubble=Config.Bind("Companion","ShowBubble",true,"Show speech above the companion.");
            showRadio=Config.Bind("Companion","ShowRadio",true,"Show offscreen speech.");
            developer=Config.Bind("Companion","DeveloperInfo",false,"Show original task and inventory details.");
            key = Config.Bind("Controls","CompanionKey",KeyCode.F7,"Open companion orders");
            support = Config.Bind("Companion","SupportMode",true,"Assist local power grids and production lines during autonomous work.");
            showActivity = Config.Bind("Companion","ShowActivity",true,"Show the companion's current action above its mecha.");
            CompanionTransit.Enabled=Config.Bind("Companion","IgnoreBodyCollisions",true,
                "The companion body can pass through obstacles and cross water. Building and player collisions remain active.").Value;
            oreTrips = Config.Bind("Companion","OreTrips",false,"Allow simulated titanium and silicon mining trips using the companion's equipment, energy and real ore deposits in this star system.");
            diagnostics = Config.Bind("Companion","LocalDiagnostics",true,"Record anonymous task events and stalls locally. No uploads.");
            LaunchContext.EnableOverlap=Config.Bind("PhaseC","Overlap",true,"Prepare paid launch rows during funded stress research.").Value;
            LaunchContext.EnableScale=Config.Bind("PhaseC","Scale",true,"Size the physical order for multiple launchers (12 rockets and 150 orbital sails per minute with Stretch off).").Value;
            LaunchContext.EnableStretch=Config.Bind("PhaseC","Stretch",true,"With Scale enabled, price 15 rockets and 180 orbital sails per minute.").Value;
            RouteOptions.SharedWalk=Config.Bind("PhaseC","SharedWalk",true,"Reuse resolved ordinary edges in one surface survey.").Value;
            RouteOptions.NearBelt=Config.Bind("PhaseC","NearBelt",true,"Use tiled planar belt costs near the origin.").Value;
            RouteOptions.PrunePlots=Config.Bind("PhaseC","PrunePlots",true,"Skip impossible plot containment comparisons.").Value;
            RouteOptions.Skyline=Config.Bind("PhaseC","Skyline",true,"Recognize rectangular clear patches.").Value;
            RouteOptions.Profile=Config.Bind("PhaseC","ProfileRoutes",false,"Report search and plot counters for sphere orders.").Value;
            try { InstallHooks(); }
            catch(Exception ex)
            {
                // A renamed target must not leave only the save or construction hooks active.
                enabled=false;
                ReleaseHooks();
                Logger.LogError("DSP Companion disabled during patch installation. Check game compatibility. "+ex);
                return;
            }
            Logger.LogInfo("DSP Companion ready. " + key.Value + " opens companion orders.");
        }

        private void InstallHooks()
        {
            harmony = new Harmony(Id);
            CampaignSave.Install(harmony, CaptureSession, OnWorldLoaded);
            Companion.Install(harmony);
            harmony.PatchAll(typeof(WorkerTick));
            harmony.PatchAll(typeof(Leave));
            harmony.PatchAll(typeof(WorldEnd));
            harmony.PatchAll(typeof(InputGuard));
            harmony.PatchAll(typeof(TypingGuard));
            harmony.PatchAll(typeof(StationFeed.OutputHook));
            harmony.PatchAll(typeof(RemoteTerrain.RawPatch));
        }

        private void ReleaseHooks()
        {
            CompanionNews.Listening=false;
            instance=null;
            PlayerStock.SlotLimit=null;
            CampaignSave.ReleaseHooks();
            Companion.Cleanup(ConstructionRecovery.Uninstall);
            if (harmony != null) Companion.Cleanup(harmony.UnpatchSelf);
            harmony=null;
        }

        private void OnDestroy()
        {
            Companion.Cleanup(ClearWorld);
            ReleaseHooks();
            if (skin != null) Destroy(skin);
            if (background != null) Destroy(background);
            if (inset!=null) Destroy(inset);
            if (button!=null) Destroy(button);
            if (highlight!=null) Destroy(highlight);
            if (tail!=null) Destroy(tail);
            if (font != null) Destroy(font);
        }

        private byte[] CaptureSession(GameData game)
        {
            EndFlight();
            return npc != null && npc.World == game ? npc.Capture() : null;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void ClearWindow()
        {
            useGUILayout=false;
            look=results=null; markedSite=null; markUntil=0; reviewing=false;
            inspectionPaused=-1;
            voice.Reset();
            heldClick=handHover=false; hitCount=0; hitQuestion=null; trading.Clear(); quoteRows.Clear();
            taking=false; nameEdit=NameText;
            pageScroll=listScroll=Vector2.zero;
            bubble.text=notice.text="";
            for(int i=0;i<3;i++) { radio[i]=false; radioHistory[i]=-100; feed[i].text=""; feedAt[i]=-100; }
        }

        private void ClearWorld()
        {
            // A load or teardown can precede construction of the voice window.
            CompanionNews.Listening=false;
            EndFlight();
            flightFailed=false;

            // A save can also be read before there is a window.
            if(editing) try { ReleaseKeys(); } catch(Exception ex) { Companion.HookFailure("release keys",ex); }
            if(voice!=null) ClearWindow();
            open=confirming=sideJob=showTrip=hasTrouble=hudActive=false;
            panelFrame=-1; panelDrag=0;
            InputGuard.Release();
            monitor = null;
            var previous = npc;
            npc = null;
            pending = null;
            open = editing = false;
            search = message = "";
            page=need=remaining=0;
            summoned=dirty=refreshList=false;
            nextVoice=nextActivity=activityWidth=0;
            if (activity != null) activity.text = "";
            tab = mode = 0;
            choice = null;
            if(choices!=null) choices.Clear();
            filtered = new Choice[0];
            try { if (previous != null) Companion.Cleanup(()=>previous.Unload(false)); }
            finally
            {
                Companion.Cleanup(AutoBuilder.ResetWorkshop);
                Companion.Cleanup(StationSupply.ResetHubs);
                Companion.Cleanup(RemoteGas.ResetGiant);
                Companion.Cleanup(SearchBudget.ForgetGame);
                Companion.Cleanup(SurfaceWalk.ForgetWalk);
                Companion.Cleanup(LegacyCleanup.EndCampaign);
                Companion.Cleanup(RemoteProject.ForgetView);
                Companion.Cleanup(RemoteIndustry.ForgetIndustry);
                Companion.Cleanup(Companion.ForgetBody);
                Companion.Cleanup(CompanionOre.ForgetPending);
                Companion.Cleanup(InterplanetaryFlight.ForgetFlight);
            }
        }

        private void OnWorldLoaded(GameData game, byte[] record)
        {
            ClearWorld();
            Companion restored;
            try
            {
                BlockRecord blocks;
                restored = Companion.ReadPending(game,ref record,out blocks);
                // LoadPaid and LoadCell attach to the factory even if the worker is discarded.
                ConstructionRecovery.Loaded(game, restored == null ? null : record);
                if(restored!=null) restored.ReadBlocks(blocks);
            }
            catch (Exception)
            {
                // CampaignSave reports the damaged file. The next companion of
                // this world still needs the build and removal events.
                Companion.Cleanup(ClearWorld);
                ConstructionRecovery.Loaded(game, null);
                throw;
            }
            npc = restored;
            CompanionNews.Listening=npc!=null;
        }

        [HarmonyPatch(typeof(Player),"GameTick")]
        private static class WorkerTick
        {
            private static void Prefix(Player __instance)
            {
                if(instance!=null && __instance==GameMain.mainPlayer) instance.RestorePose();
            }
            private static void Postfix(Player __instance, long time)
            {
                var plugin = instance;
                var worker = plugin == null ? null : plugin.npc;
                if (worker == null || worker.World!=GameMain.data || DSPGame.IsMenuDemo ||
                    __instance != GameMain.mainPlayer || GameMain.isPaused) return;
                try
                {
                    if (!plugin.diagnostics.Value) plugin.monitor = null;
                    else if (plugin.monitor == null) plugin.monitor = new CompanionDiagnostics(System.IO.Path.Combine(Paths.ConfigPath, "DspCompanion"));
                    System.Threading.Interlocked.Exchange(ref CompanionNews.Tick,time);
                    worker.Support.Enabled = plugin.support.Value;
                    CompanionOre.Enabled = plugin.oreTrips.Value;
                    worker.Tick(time);
                    if(time%60==1 && worker.Body!=null) SurfacePower.PruneMeters(worker.Body.factory,GameMain.gameTick);
                    if (plugin.monitor != null) plugin.monitor.Sample(worker,time);
                    else worker.Support.Event = null;
                }
                catch (Exception error)
                {
                    if (plugin.monitor != null) plugin.monitor.Record(time,worker,"error-"+error.GetType().Name,0);
                    Companion.Cleanup(()=>plugin.Logger.LogWarning(error));
                    Companion.Cleanup(()=>worker.Fault(time, error is InvalidOperationException ? error.Message :
                        "동료 작업 중 오류가 발생했습니다. " + error.GetType().Name + " · BepInEx 로그를 확인하세요."));
                    Companion.Cleanup(()=>plugin.FaultNotice(worker,time,error is InvalidOperationException ? error.Message : "작업 중 오류가 발생했습니다."));
                }
            }
        }

        [HarmonyPatch(typeof(GameData),"LeavePlanet")]
        private static class Leave
        {
            private static void Prefix(GameData __instance)
            {
                if (instance != null && instance.npc != null && instance.npc.World == __instance)
                {
                    instance.EndFlight();
                    Companion.Cleanup(instance.npc.LeavePlanet);
                }
            }
        }

        [HarmonyPatch(typeof(GameData),"Destroy")]
        private static class WorldEnd
        {
            private static void Prefix(GameData __instance)
            {
                if (instance != null && (instance.npc == null || instance.npc.World == __instance))
                    Companion.Cleanup(instance.ClearWorld);
            }
        }

        private void Summon()
        {
            var game = GameMain.data;
            var player = GameMain.mainPlayer;
            var planet = GameMain.localPlanet;
            if (game == null || game.guideRunning || planet == null || !planet.loaded || !planet.factoryLoaded ||
                planet.type == EPlanetType.Gas || player == null || !player.isAlive || player.planetData != planet ||
                player.movementState != EMovementState.Walk || (object)player.controller==null || player.controller.actionWalk==null || !player.controller.actionWalk.isGrounded)
                throw new InvalidOperationException("착륙 안내가 끝난 후 고체 행성 지상에서 동료를 호출할 수 있습니다.");
            Vector3 stand;
            if (!Companion.TryStand(planet, player.position, SurfaceGround.TryWalkPoint, out stand))
                throw new InvalidOperationException("주변에 동료가 설 공간이 없습니다. 빈 땅으로 이동하세요.");
            var created = new Companion(game,planet.id,stand);
            created.SetRunning(false,"목표를 선택하고 아래에서 지시하세요.");
            created.Materialize();
            npc = created;
            summoned=true;
            CompanionNews.Listening=true;
            nextVoice=0;
        }

        private void Update()
        {
            SearchBudget.Sample(Time.unscaledDeltaTime);
            RestorePose();
            hudActive=false;
            if(useGUILayout!=open) useGUILayout=open;
            try
            {
                if (npc != null && npc.Body != null && !npc.Offscreen && npc.Body.mechaArmorModel!=null) npc.Body.mechaArmorModel._Update();
            }
            catch(Exception ex) { FlightFailure(ex); EndFlight(); }
            if((look!=null || results!=null) && (GameMain.isPaused || GameMain.isFullscreenPaused) && inspectionPaused<0) inspectionPaused=Time.unscaledTime;
            if (!GameMain.isRunning || GameMain.data==null || GameMain.instance==null || GameMain.instance.isMenuDemo) return;
            try
            {
                float time=Time.unscaledTime;
                if(!VFInput.inFullscreenGUI)
                {
                    if(pending!=null)
                    {
                        var command=pending;
                        pending=null; message="";
                        try { command(); }
                        catch(InvalidOperationException error) { Logger.LogWarning(error); message=error.Message; }
                        nextActivity=0;
                    }
                    if(Input.GetKeyDown(key.Value) && (open || !VFInput.inputing) && !BuildKeyTaken())
                    {
                        useGUILayout=open=!open; editing=false;
                        if(!open) ReleaseKeys();
                        if(open)
                        {
                            panel=new Rect(panelX.Value<0 ? Math.Max(12,Screen.width/Scale-704) : panelX.Value,
                                panelY.Value<0 ? 76 : panelY.Value,430,150);
                            Navigate(0);
                        }
                    }
                    if(open && refreshList) { refreshList=false; Refresh(); dirty=false; }
                    if(open && dirty) { dirty=false; Filter(); }
                }
                if(savePosition && !Input.GetMouseButton(0))
                {
                    savePosition=false;
                    panelX.Value=panel.x; panelY.Value=panel.y;
                }
                voice.Setting=chatter.Value;
                if(npc!=null && npc.World==GameMain.data && !CompanionVoice.Paused)
                {
                    try { InspectionStep(time); }
                    catch(Exception ex) { DropInspection("invalid"); Debug.LogWarning(ex); }
                    voice.Respond(time);
                    if(!VFInput.inFullscreenGUI && InterfaceVisible()) Interact();
                    else { handHover=false; hitCount=0; }
                    if(!GameMain.isPaused && npc.CollectItem>0 && InReach(GameMain.mainPlayer))
                    {
                        int id=npc.CollectItem,n=npc.CollectCount;
                        npc.CollectItem=npc.CollectCount=0;
                        try { Trade(true,id,n,false); }
                        finally { npc.EndEscort("give"); }
                    }
                }
                if(npc!=null && npc.World==GameMain.data && !GameMain.isPaused && time>=nextVoice && !CompanionVoice.Paused)
                {
                    nextVoice=time+.25f;
                    bool first=string.IsNullOrEmpty(voice.Description);
                    voice.Observe(npc,time);
                    if(voice.Open!=null && !open && !hudActive) voice.RefreshButtons(time);
                    PowerWarning(time);
                    if(voice.Showing && voice.Open.At!=feedAt[0]) nextActivity=0;
                    if(first && !string.IsNullOrEmpty(voice.Description))
                    {
                        if(!string.IsNullOrEmpty(SaveNotice) && SaveNotice.Contains("읽지 못해")) voice.Say("save.read");
                        if(summoned) voice.Say("meet.first");
                        else voice.Greet(npc);
                        summoned=false;
                    }
                }
                if(npc!=null)
                {
                    float alpha;
                    hudActive=time<markUntil || marker.Value!=Marker.Off || handHover || showActivity.Value && Trip==null && !npc.Offscreen && npc.Body!=null ||
                        showBubble.Value && voice.Current(time,out alpha)!=null ||
                        showRadio.Value && (time-feedAt[0]<8 || voice.Current(time,out alpha)!=null);
                }
                if(!CompanionVoice.Paused && skin!=null && time>=nextActivity && (open || hudActive)) RefreshActivity();
            }
            catch(Exception ex) { CompanionVoice.Fail(ex); }
        }

        // PlayerEffect also drives the human camera and world effects. Keep that
        // behaviour disabled on the second player and only drive its own nozzles.
        private static void UpdateThrusters(Player worker,bool running)
        {
            var effect=worker.effect;
            if(effect==null || effect.backEngineEffect==null) return;
            bool flying=running && (worker.movementState==EMovementState.Fly ||
                instance!=null && instance.flightBody==worker && !instance.hiddenFlight) && worker.gameObject.activeInHierarchy;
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

        #region links
        // Companion.Trip reads the project that last advanced the paid travel clock.
        private RemoteProject.TripView Trip { get { return npc==null ? null : npc.Trip; } }
        // Keep the original helper signature for older callers.
        private static T Link<T>(Type type,object target,string member,T fallback)
        {
            var c=target as Companion;
            object value=null;
            if(type==typeof(CampaignSave) && member=="Notice") value=CampaignSave.Notice;
            if(c!=null && member=="ReturnsToSphere") value=c.ReturnsToSphere;
            if(c!=null && member=="Trouble") value=c.Trouble;
            if(c!=null && member=="RetryAt") value=c.RetryAt;
            return value is T ? (T)value : fallback;
        }
        private bool ReturnsToSphere { get { return npc!=null && npc.ReturnsToSphere; } }
        private string Trouble { get { return npc==null ? null : npc.Trouble; } }
        private long RetryAt { get { return npc==null ? 0 : npc.RetryAt; } }
        private string SaveNotice { get { return CampaignSave.Notice; } }
        private void BackToSphere()
        {
            if(ReturnsToSphere) npc.ReturnToSphere();
        }

        private ConfigEntry<PlayerStock.Policy> take;
        private static readonly string[] TakeLabels={"다","여유분만","안 함"};
        private int takeIndex;
        private void BindTaking()
        {
            take=Config.Bind("Companion","TakeFromPlayer",PlayerStock.Policy.Surplus,"Take supplies from player sources (All, Surplus, None).");
            PlayerStock.FromPlayer=take.Value;
            take.SettingChanged+=(sender,args)=>PlayerStock.FromPlayer=take.Value;
        }
        private void ChangeTaking(int index)
        {
            take.Value=(PlayerStock.Policy)index;
            PlayerStock.FromPlayer=take.Value;
        }
        #endregion

        private bool confirming,sideJob,showTrip,hasTrouble,hudActive;
        private int buildKeyFrame=-1;
        private float tripShare;
        private readonly GUIContent sideText=new GUIContent();
        private float sideHeight;
        private void FaultNotice(Companion worker,long tick,string reason)
        {
            CompanionNews.Tell(worker.Running ? "error" : "error.stop");
            EndFlight();
            nextActivity=0;
        }
        private static bool BuildKeyBusy()
        {
            var root=UIRoot.instance;
            var game=root==null ? null : root.uiGame;
            var menu=game==null ? null : game.buildMenu;
            if(menu==null || !menu.active) return false;
            if(menu.isDismantleMode || menu.isUpgradeMode) return true;
            if(menu.childGroup==null || !menu.childGroup.activeSelf) return false;
            // F1 to F10 pick one of ten buttons. A seventh place without a known building leaves the key free.
            int place=menu.currentCategory*100+7;
            foreach(var item in LDB.items.dataArray)
                if(item!=null && item.BuildIndex==place)
                    return menu.showButtonsAnyways || GameMain.history.ItemUnlocked(item.ID);
            return false;
        }
        private int buildKeyTips;
        private bool BuildKeyTaken()
        {
            if(key.Value!=KeyCode.F7 || !BuildKeyBusy() && buildKeyFrame!=Time.frameCount) return false;
            if(!open && buildKeyTips<3)
            {
                buildKeyTips++;
                UIRealtimeTip.Popup("지금은 건설 메뉴가 F7을 씁니다. 메뉴를 닫고 누르면 동료 창이 열립니다.",false);
            }
            return true;
        }
        // A text field that was in use must not keep the keyboard after the window is gone.
        private static void ReleaseKeys()
        {
            GUIUtility.keyboardControl=0;
        }

        private PlanetData arrivalFrom,approachFrom;
        private long arrivalEnd;
        private Player flightBody;
        private Transform flightModel;
        private Vector3 restPosition;
        private Quaternion restRotation;
        private Renderer[] flightRenderers;
        private bool[] wasEnabled;
        private bool flightFailed,hiddenFlight,offset;
        // AnimationModule is present in the game, not in the mod's compile references.
        // Bind the native fly clip once, without modifying movementState.
        private Action sample;
        private Action<bool> enableClip;
        private Action<float> setWeight,setTime;
        private Func<bool> enabledClip;
        private Func<float> weight,clipTime;
        private static T ClipMethod<T>(object target,string name) where T:class
        {
            return Delegate.CreateDelegate(typeof(T),target,target.GetType().GetMethod(name)) as T;
        }
        private bool hoverEnabled;
        private float hoverWeight,hoverTime;

        private void FlightFailure(Exception ex)
        {
            if(flightFailed) return;
            flightFailed=true;
            try { Logger.LogWarning("Companion flight view disabled: "+ex.Message); } catch(Exception) { }
        }
        private void RestorePose()
        {
            if(!offset) return;
            offset=false;
            try
            {
                if(flightModel!=null)
                {
                    flightModel.localPosition=restPosition;
                    flightModel.localRotation=restRotation;
                }
                if(sample!=null && flightBody!=null)
                {
                    setWeight(hoverWeight); setTime(hoverTime); enableClip(hoverEnabled);
                }
            }
            catch(Exception ex) { FlightFailure(ex); }
        }
        private void HideFlight(bool hide)
        {
            if(hiddenFlight==hide) return;
            hiddenFlight=hide;
            for(int i=0;i<flightRenderers.Length;i++)
            {
                var r=flightRenderers[i];
                if(r==null) continue;
                if(hide) wasEnabled[i]=r.enabled;
                r.enabled=!hide && wasEnabled[i];
            }
        }
        private void EndFlight()
        {
            RestorePose();
            arrivalFrom=approachFrom=null;
            try
            {
                HideFlight(false);
                if(flightBody!=null) UpdateThrusters(flightBody,false);
            }
            catch(Exception ex) { FlightFailure(ex); }
            flightModel=null; flightBody=null; sample=null; flightRenderers=null; wasEnabled=null;
            enableClip=null; setWeight=setTime=null; enabledClip=null; weight=clipTime=null;
        }

        // Only the model child moves. The rigidbody, position, planet, movement
        // state and the construction drone ledger keep their simulation values.
        private void RenderFlight()
        {
            try
            {
                var trip=Trip;
                if(npc!=null && npc.Following && !flightFailed)
                {
                    if(flightBody!=null || hiddenFlight) EndFlight();
                    approachFrom=npc.FollowOrigin;
                    return;
                }
                if(approachFrom!=null && npc!=null && npc.Body!=null)
                {
                    arrivalFrom=approachFrom;
                    arrivalEnd=GameMain.gameTick+210;
                }
                approachFrom=null;
                var arrival=arrivalFrom;
                if(arrival!=null && (trip!=null || npc==null || !npc.Running && !npc.Finished || !GameMain.isRunning || GameMain.gameTick>=arrivalEnd))
                    arrival=arrivalFrom=null;
                bool unseen=npc!=null && npc.FlightDue && trip==null;
                if(flightFailed || trip==null && arrival==null && !unseen || npc==null || npc.Body==null || npc.Offscreen || !GameMain.isRunning ||
                    GameMain.localPlanet==null || npc.Body.planetData!=GameMain.localPlanet || GameMain.data!=npc.World)
                { if(flightBody!=null || hiddenFlight || arrivalFrom!=null) EndFlight(); return; }
                var b=npc.Body;
                if(flightBody!=b)
                {
                    EndFlight();
                    arrivalFrom=arrival;
                    var model=b.controller.model;
                    if(model==null || model==b.transform || !model.IsChildOf(b.transform))
                        throw new InvalidOperationException("No separate mecha model");
                    flightBody=b; flightModel=model;
                    flightRenderers=b.gameObject.GetComponentsInChildren<Renderer>(true);
                    wasEnabled=new bool[flightRenderers.Length];
                    var animator=b.animator;
                    object clip=typeof(PlayerAnimator).GetField("fly_0").GetValue(animator);
                    object anim=typeof(PlayerAnimator).GetField("anim").GetValue(animator);
                    if(clip!=null && anim!=null)
                    {
                        enableClip=ClipMethod<Action<bool>>(clip,"set_enabled");
                        setWeight=ClipMethod<Action<float>>(clip,"set_weight");
                        setTime=ClipMethod<Action<float>>(clip,"set_normalizedTime");
                        enabledClip=ClipMethod<Func<bool>>(clip,"get_enabled");
                        weight=ClipMethod<Func<float>>(clip,"get_weight");
                        clipTime=ClipMethod<Func<float>>(clip,"get_normalizedTime");
                        sample=ClipMethod<Action>(anim,"Sample");
                    }
                }
                // Only ease the visible child down once the whole leg has been paid.
                float f=unseen ? 1 : arrival==null ? trip.Elevation : Mathf.Clamp01((arrivalEnd-GameMain.gameTick)/210f);
                HideFlight(f>=1);
                UpdateThrusters(b,!hiddenFlight);
                if(hiddenFlight) return;
                Vector3 up=b.transform.up;
                Vector3 aim=(Vector3)Maths.QInvRotateLF(b.planetData.runtimeRotation,
                    ((arrival ?? trip.TargetPlanet).uPosition-b.planetData.uPosition).normalized);
                if(b.transform.parent!=null) aim=b.transform.parent.TransformDirection(aim).normalized;
                // Below the horizon, clear the limb along the great circle first.
                Vector3 tangent=aim-up*Vector3.Dot(aim,up);
                if(tangent.sqrMagnitude<.00001f) tangent=b.transform.forward;
                tangent.Normalize();
                float turn=Mathf.SmoothStep(0,1,Mathf.Clamp01(f*5));
                float u=Mathf.Clamp01((f-.09f)/.91f);
                float h=u*u;
                Vector3 route=Vector3.Dot(aim,up)>0 ? aim : tangent;
                restPosition=flightModel.localPosition;
                restRotation=flightModel.localRotation;
                if(sample!=null)
                {
                    hoverEnabled=enabledClip(); hoverWeight=weight(); hoverTime=clipTime();
                }
                offset=true;
                if(sample!=null)
                {
                    enableClip(true); setWeight(turn); setTime(Time.time*.44f); sample();
                }
                flightModel.position+=up*(h*95)+route*(h*h*920);
                flightModel.rotation=Quaternion.Slerp(flightModel.rotation,
                    Quaternion.LookRotation(tangent,up)*Quaternion.Euler(42*h,0,0),turn);
            }
            catch(Exception ex) { FlightFailure(ex); EndFlight(); }
        }

        private void LateUpdate()
        {
            try
            {
                RenderFlight();
                if (npc != null && npc.Body != null && !npc.Offscreen && npc.Body.mechaArmorModel!=null)
                {
                    npc.Body.mechaArmorModel._LateUpdate();
                    if(flightBody==null) UpdateThrusters(npc.Body,npc.Running);
                }
            }
            catch(Exception ex) { FlightFailure(ex); EndFlight(); }
            if (npc == null || !npc.Running || npc.Body == null || npc.Visiting || npc.Following || npc.Escort!=null || npc.RetryAt>GameMain.gameTick || !(npc.SphereOrder || oreTrips.Value) ||
                !GameMain.isRunning || GameMain.isPaused || GameMain.data != npc.World) return;
            try { CompanionOre.SettleOre(npc.Body,true); }
            catch (Exception error)
            {
                Logger.LogWarning(error);
                long tick=GameMain.gameTick;
                const string reason="광석 인수 중 오류가 발생했습니다.";
                Companion.Cleanup(()=>npc.Fault(tick,reason));
                FaultNotice(npc,tick,reason);
            }
        }

        private void Refresh()
        {
            choices.Clear();
            var history = GameMain.history;
            if(history==null || LDB.items==null || LDB.techs==null || LDB.recipes==null) { Filter(); return; }
            if (tab == (int)CompanionGoal.Factory)
            {
                var recipes = new LayoutPlanner(history).GetRecipes(history).ToList();
                foreach (int starter in new[] { 1101,1201 })
                {
                    var recipe = starter == 1101 ? LDB.recipes.dataArray.FirstOrDefault(r => r != null &&
                        r.Type == ERecipeType.Smelt && r.Results != null && r.Results.Length == 1 &&
                        r.Results[0] == starter) : LDB.items.Select(starter)==null ? null : LDB.items.Select(starter).maincraft;
                    if (recipe != null && !recipes.Contains(recipe)) recipes.Add(recipe);
                }
                foreach (var recipe in recipes)
                    if(recipe!=null && recipe.Results!=null) foreach (int output in recipe.Results.Distinct())
                    {
                        string name = CompanionActivity.ItemName(output) ?? "물품";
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
            foreach(var row in choices) row.Caption.text=row.Label;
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
            var human=GameMain.mainPlayer;
            bool remote=npc!=null && planet!=null && npc.Planet!=planet.id;
            // Called to another planet, the companion lands where the person stands.
            if (npc==null || planet==null || !planet.factoryLoaded || planet.factory==null || planet.type==EPlanetType.Gas ||
                npc.Following || (remote ? goal==CompanionGoal.Automatic || human==null || human.sailing ||
                    human.planetData!=planet || !human.isAlive : npc.Body==null || npc.Body.planetData!=planet))
                throw new InvalidOperationException("동료 합류 후 목표를 설정할 수 있습니다.");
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
                order = new ProductionOrder { Planet = planet.id, Landing = (remote ? human : npc.Body).position.normalized,
                    Recipe = target, Product = choice.Product, Rate = perMinute, Kind = mode == 0 ? ProductionOrderKind.Chain :
                        mode == 1 ? ProductionOrderKind.Layout : ProductionOrderKind.Stockpile };
            }
            if (goal == CompanionGoal.Supply && (!int.TryParse(amount, out count) || count <= 0 || count > 100000))
                throw new InvalidOperationException("목표 보유량은 1~100,000 사이의 정수로 입력하세요.");
            if (goal == CompanionGoal.Research && GameMain.history.TechUnlocked(target))
                throw new InvalidOperationException("이미 연구를 완료했습니다. 목록을 새로 고치세요.");
            if(goal==CompanionGoal.Automatic && (planet.type==EPlanetType.Gas || !planet.loaded))
                throw new InvalidOperationException("건설 가능한 행성에 착륙한 후 다시 시도하세요.");
            if(goal==CompanionGoal.Automatic && (npc.SphereOrder || npc.Visiting) && npc.Running && !confirming)
            { confirming=true; pageScroll=Vector2.zero; return; }
            confirming=false;
            bool request=npc.CanWish(goal,order!=null && order.Kind==ProductionOrderKind.Chain && !remote);
            try { npc.Assign(goal, target, count, order); }
            catch(Exception error)
            {
                if(voice==null) throw;
                Logger.LogWarning(error); message=error.Message; pageScroll=Vector2.zero; return;
            }

            EndFlight();
            if(remote) npc.Unload(true);
            // The rest is for the window.
            if(voice==null) return;
            if(request && (npc.RequestWait!=null || npc.RequestLabel==null)) { Navigate(0); return; }
            var research=goal==CompanionGoal.Research && LDB.techs!=null ? LDB.techs.Select(target) : null;
            voice.Say("order."+CompanionVoice.Goals[tab],order!=null ? order.Product :
                goal==CompanionGoal.Supply ? target : 0,count,research==null ? null : research.name);
            Navigate(0);
        }

        private string GoalLabel()
        {
            if (npc.Goal == CompanionGoal.Research)
            {
                var tech = LDB.techs==null ? null : LDB.techs.Select(npc.Target);
                return "연구 · " + (tech == null ? "기술 확인 필요" : tech.name);
            }
            if (npc.Goal == CompanionGoal.Factory)
            {
                var order = ConstructionRecovery.GetOrder(npc.World);
                if (order == null) return "생산 목표 확인 필요";
                var planet = npc.World.galaxy.PlanetById(order.Planet);
                return (planet == null ? "" : planet.displayName + " · ") + (CompanionActivity.ItemName(order.Product) ?? "물품") +
                    " " + order.Rate.ToString("0.##") + "/분 · " + Modes[order.Kind == ProductionOrderKind.Chain ? 0 :
                    order.Kind == ProductionOrderKind.Layout ? 1 : 2];
            }
            if (npc.Goal == CompanionGoal.Supply)
                return (CompanionActivity.ItemName(npc.Target) ?? "물품") + " · " + (npc.Body == null || npc.Body.package==null ? "" :
                    npc.Body.package.GetItemCount(npc.Target) + " / ") + npc.Quantity + "개 확보";
            return npc.SphereOrder ? "다이슨 스피어 한 겹 완공 및 발전" : "지정된 목표 없음";
        }


        private void Navigate(int target)
        {
            confirming=false;
            page=target; pageScroll=Vector2.zero;
            message=""; editing=false;
            refreshList=page==1;
            nextActivity=0;
        }

        private FactoryInspection look,results;
        private int spoken;
        private float lookLimit,reportAt,reviewAt,expireAt,markUntil,dialogAt;
        private float inspectionPaused=-1;
        private bool reviewing;
        private Vector3 marked;
        private PlanetFactory markedSite;
        private readonly GUIContent inspectionPin=new GUIContent();
        private readonly GUIContent[] findings=Rows(3);
        private static PlanetFactory InspectionSite()
        {
            var planet=GameMain.localPlanet;
            var p=GameMain.mainPlayer;
            return planet!=null && planet.loaded && planet.factoryLoaded && p!=null && p.isAlive && !p.sailing &&
                p.planetData==planet && planet.factory!=null && planet.factory.entityPool!=null &&
                planet.factory.factorySystem!=null && planet.factory.powerSystem!=null ? planet.factory : null;
        }
        internal static bool InspectionIdle(PlanetFactory site)
        {
            var p=instance;
            return p!=null && p.look==null && (p.results==null || p.results.Site!=site || Time.unscaledTime>=p.expireAt) &&
                !p.open && Time.unscaledTime-p.dialogAt>30 &&
                InspectionSite()==site && InterfaceVisible();
        }
        private bool InspectFactory(bool asked)
        {
            var site=InspectionSite();
            if(site==null) return false;
            if(look!=null && look.Site!=site || results!=null && results.Site!=site) DropInspection("planet");
            bool busy=look!=null;
            if(!busy)
            {
                if(voice.Open!=null && (voice.Open.Finding!=null || voice.Open.Cue=="inspect.hint")) voice.Open=null;
                look=new FactoryInspection(site) { HydrogenWait=()=>npc!=null && npc.InspectionHydrogen(site) };
                lookLimit=Time.unscaledTime+300; reportAt=Time.unscaledTime+4; spoken=0;
            }
            string key=!busy ? "inspect.start" : look==results ? "inspect.reporting" : "inspect.busy";
            voice.Inspection(key,new CompanionLines.Values { N=look.Progress },null,"",asked);
            Debug.Log("DSP Layout Planner site search: "+key+" planet="+site.planetId+" percent="+look.Progress);
            nextActivity=0;
            return true;
        }
        private void DropInspection(string reason)
        {
            if(look!=null || results!=null) Debug.Log("DSP Layout Planner site search: inspect drop reason="+reason);
            bool interrupted=look!=null && look!=results;
            if(npc!=null) npc.ClearInspectionQuotes();
            look=results=null; markedSite=null; markUntil=0; reviewing=false; nextActivity=0;
            inspectionPaused=-1;
            if(voice.Open!=null && (voice.Open.Finding!=null || voice.Open.Cue=="inspect.hint")) voice.Open=null;
            if(interrupted) voice.Inspection("inspect.drop",new CompanionLines.Values(),null,"",false);
        }
        private static string InspectionPlace(Vector3 at)
        {
            var p=GameMain.mainPlayer;
            if(p==null || p.planetData==null) return "";
            return Bearing(p.position,at)+" "+Mathf.RoundToInt(SurfaceGround.ArcLength(p.planetData,p.position,at))+"m";
        }
        private static string InspectionReason(FactoryInspection.Sample s)
        {
            string item=CompanionActivity.ItemName(s.Item);
            switch(s.Cause)
            {
                case "grid": return "전력망 미연결";
                case "power": return "전력 공급 10% 미만";
                case "waiting": return item+" 입고 대기";
                case "energy": return item+" 대기 · 충전량 없음";
                case "uncharged": return "전력망 미연결 · 드론 출발 전력 없음";
                case "drones": return item+" 대기 · 드론 없음";
                case "ships": return item+" 대기 · 운반선 없음";
                case "full": return item+" 적재 한도 도달";
                case "fuel": return "연료 소진 · 전력 부족";
                case "vein": return "채굴 가능한 광맥 없음";
                case "recipe": return "생산법 미지정";
                default: return item+" 부족";
            }
        }
        private void SpeakFinding(FactoryInspection.Row row,bool gone)
        {
            var s=row.First;
            string key=gone ? row.Members.Count==1 ? "gone.one" : "gone" :
                s.Missing && row.Behind>0 ? "chain" : s.Cause=="grid" ? "power" :
                s.Cause=="drones" || s.Cause=="ships" || s.Cause=="energy" || s.Cause=="waiting" ? "tower" : s.Cause;
            string at=InspectionPlace(s.At);
            var words=new CompanionLines.Values { N=gone ? row.Members.Count : row.Remaining,M=row.Behind,Planet=at,
                What=CompanionActivity.ItemName(s.Proto),Item=CompanionActivity.ItemName(s.Item) };
            string hydrogen="";
            if(key=="hydrogen")
            {
                words.Tech=row.Rate;
                var grid=row.Site.powerSystem.netPool[s.Grid];
                hydrogen=" grid="+s.Grid+" capacityAfter="+(grid.energyCapacity-row.Capacity)+
                    " load="+(grid.energyRequired+grid.energyExport+grid.energyCharge)+
                    " hydrogenPM="+row.Burn.ToString("F2",CultureInfo.InvariantCulture);
            }
            if(key=="power" || key=="tower") words.Tech=CompanionLines.InspectionNote(s.Cause,0);
            string tail=!gone && key!="chain" && row.Behind>0 ? " "+CompanionLines.InspectionNote("behind",row.Behind) : "";
            if(!voice.Inspection("inspect."+key,words,gone ? null : row,tail,false)) return;
            if(!gone) row.Reported=true;
            nextActivity=0;
            if(gone) Debug.Log("DSP Layout Planner site search: inspect gone at="+at);
            else Debug.Log("DSP Layout Planner site search: inspect finding cause="+s.Cause+" item="+s.Item+
                " machine="+s.Proto+" count="+row.Remaining+" behind="+row.Behind+" at="+at+
                hydrogen+
                " answers="+string.Join(",",voice.Open.Buttons.Select(b=>b.Action).ToArray()));
        }
        private void InspectionStep(float time)
        {
            var ui=UIRoot.instance==null ? null : UIRoot.instance.uiGame;
            if(open || VFInput.inputing || VFInput.onGUI || VFInput.inFullscreenGUI || ui==null || ui.isCursorNeeded)
                dialogAt=time;
            if(markedSite!=null && (time>=markUntil || markedSite!=InspectionSite())) { markedSite=null; markUntil=0; }
            if(look==null && results==null) return;
            if(GameMain.isPaused || GameMain.isFullscreenPaused) return;
            if(inspectionPaused>=0)
            {
                float duration=time-inspectionPaused;
                if(look!=null && results!=look) lookLimit+=duration;
                reportAt+=duration; reviewAt+=duration; expireAt+=duration;
                inspectionPaused=-1;
                Debug.Log("DSP Layout Planner site search: inspect resume seconds="+duration);
            }
            var site=InspectionSite();
            if(look!=null && look.Site!=site || results!=null && results.Site!=site) { DropInspection("planet"); return; }
            if(look!=null)
            {
                if(results!=look)
                {
                    if(time>=lookLimit) { DropInspection("timeout"); return; }
                    int before=look.Slices;
                    if(look.Advance())
                    {
                        npc.ClearInspectionQuotes();
                        results=look; reviewing=false; expireAt=time+1200; reviewAt=time+10; nextActivity=0;
                    }
                    else if(before!=look.Slices) return;
                }
                if(results==look && (time>=expireAt || !reviewing && (time<reviewAt || results.Rows.Count==0) &&
                    time>=reportAt && voice.InspectionReady)) ReportInspection(time);
            }
            if(results==null) return;
            if(time>=expireAt && results!=look)
            {
                if(voice.Open!=null && voice.Open.Finding!=null) voice.Open=null;
                npc.ClearInspectionQuotes();
                results=null; nextActivity=0; return;
            }
            if(results.Recovered.Count>0 && look==null && voice.InspectionReady)
            {
                var recovered=results.Recovered.Dequeue();
                if(voice.Setting!=CompanionVoice.Amount.Off) SpeakFinding(recovered,true);
            }
            if(results.Rows.Count==0 || time<reviewAt) return;
            if(!reviewing) { results.Recheck(); reviewing=true; }
            if(!results.Advance()) return;
            reviewing=false; reviewAt=time+10;
            if(voice.Open!=null && voice.Open.Finding!=null && (voice.Open.Finding.Retire ||
                voice.Open.Finding.Question!=voice.Open)) voice.Open=null;
            nextActivity=0;
        }
        private void ReportInspection(float time)
        {
            // At the end of the results window, count any unsaid rows in the summary.
            if(time>=expireAt) look.OtherGroups+=look.Rows.Count(r=>!r.Reported && !r.Retire);
            var row=time>=expireAt ? null : look.Rows.Find(r=>!r.Reported);
            if(row!=null)
            {
                if(!row.Current() || row.First.Cause=="hydrogen" && (!row.SparePower() || !look.HydrogenWait()))
                { reportAt=reviewAt; return; }
                SpeakFinding(row,false);
                if(!row.Reported) { reportAt=time+1; return; }
                spoken++;
                reportAt=time+10;
                return;
            }
            string tail=look.Rest>0 ? " "+CompanionLines.InspectionNote("rest",look.Rest) : "";
            int grid=look.SlowGrid;
            var ps=look.Site.powerSystem;
            if(grid>0 && ps.netPool!=null && grid<ps.netCursor && grid<ps.netPool.Length &&
                ps.netPool[grid]!=null && ps.netPool[grid].id==grid)
            {
                double ratio=ps.netPool[grid].consumerRatio;
                if(ratio>=.1 && ratio<.9) tail+=" "+CompanionLines.InspectionNote("slow",(int)(100*ratio));
            }
            if(look.Own>0) tail+=" "+CompanionLines.InspectionNote("own",look.Own);
            string cue=look.OtherGroups>0 ? (spoken>0 ? "inspect.more" : "inspect.unspoken") : spoken>0 ? "inspect.done" :
                tail.Length>0 ? "inspect.summary" : "inspect.none";
            voice.Inspection(cue,new CompanionLines.Values { N=look.OtherGroups },null,tail,false);
            Debug.Log("DSP Layout Planner site search: inspect done machines="+look.Machines+" still="+look.Still+
                " slices="+look.Slices+" ms="+look.Milliseconds.ToString("F2",CultureInfo.InvariantCulture)+
                " own="+look.Own+" rest="+look.Rest+" other="+look.OtherGroups+" cue="+cue);
            look=null; expireAt=time+1200; nextActivity=0;
        }
        private bool ShowInspection(FactoryInspection.Row row)
        {
            if(results==null || results.Site!=InspectionSite() || !results.Rows.Contains(row) || row.Retire) return false;
            markedSite=results.Site; marked=row.First.At; markUntil=Time.unscaledTime+60; nextActivity=0;
            Debug.Log("DSP Layout Planner site search: inspect show at="+marked);
            return true;
        }
        private float InspectionHeight
        {
            get { return results==null || results.Rows.Count==0 ? 0 : 44+results.Rows.Count*82; }
        }
        private void DrawInspection(float y)
        {
            if(InspectionHeight==0) return;
            Card(y,InspectionHeight,"점검 결과");
            for(int i=0;i<results.Rows.Count;i++)
            {
                var row=results.Rows[i];
                GUI.Label(new Rect(13,y+29+i*82,278,81),findings[i],detail);
                if(Button(295,y+31+i*82,82,"위치 표시")) pending=()=>ShowInspection(row);
                var q=row.Question;
                if(q!=null && row.Offer && Button(295,y+65+i*82,82,
                    row.Favour=="link" ? "전기 연결" : row.Favour=="fuel" ? "연료 보충" : "드론 보충"))
                    pending=()=>{
                        if(!Execute(row.Favour,q)) message=npc.AwayNote(false) ?? "지원 대상 또는 자재 변경";
                        else if(voice.Open==q) voice.Open=null;
                    };
            }
        }

        private void Talk(string topic)
        {
            if(npc==null) return;
            if(topic=="inspect") { InspectFactory(true); return; }
            npc.ActivityAlong();
            if((topic=="come" || topic=="follow" || topic=="along") && npc.Across)
            {
                npc.AskAlong();
                return;
            }
            if((topic=="work" || topic=="home" || topic=="go") && npc.AlongPending)
            {
                npc.WorkAlong(topic);
                return;
            }
            if(topic=="come" || topic=="follow" || topic=="work")
            {
                string reason=topic=="work" ? null : CannotCome();
                if(reason==null) Execute(topic,null);
                voice.Command(topic,reason,Time.unscaledTime);
                return;
            }
            if(topic=="rest" || topic=="go") npc.StopBuild();
            if(npc.Escort!=null && (topic=="go" || topic=="rest")) npc.EndEscort(topic);
            voice.Ask(npc,topic,Time.unscaledTime);
            if(topic=="rest" || topic=="go")
            {
                bool run=topic=="go";
                if(!npc.Finished && npc.Running!=run)
                {
                    npc.SetRunning(run,run ? "작업을 재개합니다." : "작업을 일시 정지했습니다.");
                    EndFlight();
                }
            }
        }

        private void ToggleWork()
        {
            if(npc==null) return;
            if(npc.Escort!=null) { Talk(npc.Visiting ? "home" : "work"); return; }
            if(npc.Finished) return;
            bool resume=hasTrouble || !npc.Running;
            npc.SetRunning(resume,resume ? "작업을 재개합니다." : "작업을 일시 정지했습니다.");

            EndFlight();
            voice.Say(npc.Running ? "order.resume" : "order.pause");
        }

        private bool InReach(Player p)
        {
            var b=npc==null ? null : npc.Body;
            return npc!=null && !npc.OnExpedition && npc.Expedition==null && !npc.Following && p!=null && b!=null && !npc.Offscreen && p.isAlive && b.isAlive && p.package!=null && b.package!=null &&
                p.package!=b.package && p.planetData!=null && p.planetData==b.planetData && !p.sailing && !b.sailing && (p.position-b.position).sqrMagnitude<=900;
        }

        internal static int OriginalLimit(PlanetFactory site,StationComponent h,StationStore s)
        {
            var worker=instance==null ? null : instance.npc;
            return worker==null || site==null || site.planet==null || worker.World!=site.gameData || s.localLogic!=ELogisticStorage.Demand ?
                s.max : worker.OriginalLimit(site,h,s);
        }
        private bool SamePlanet()
        {
            var p=GameMain.mainPlayer;
            return npc!=null && p!=null && p.isAlive && p.planetData!=null && p.planetData==GameMain.localPlanet &&
                !npc.Offscreen && !npc.OnExpedition && npc.Expedition==null && npc.Body!=null && npc.Body.isAlive && npc.Body.planetData==p.planetData;
        }
        private string CannotCome()
        {
            return npc.Expedition==null && (arrivalFrom!=null || approachFrom!=null) ? "지금 착륙 중이야" : npc.CannotCome();
        }
        private void OpenPage(int target)
        {
            if(!open)
            {
                panel=new Rect(panelX.Value<0 ? Math.Max(12,Screen.width/Scale-704) : panelX.Value,
                    panelY.Value<0 ? 76 : panelY.Value,430,150);
                open=useGUILayout=true;
            }
            Navigate(target);
        }
        private bool CanResume()
        {
            return npc!=null && (npc.AlongPending || npc.BuildStatus!=null || npc.Escort!=null || !npc.Running && !npc.Finished);
        }
        // Some variants of the same warning have no replies. Reuse the cue's
        // own replies on those texts only, after normal dialogue cooldowns.
        private void PowerWarning(float time)
        {
            if(voice.Log.Count==0) return;
            var line=voice.Log[voice.Log.Count-1];
            if(line.Human || line.At!=time || line.Text==null) return;
            // Safety can queue a percentage several seconds before it is spoken.
            // Match the spoken number, then let CanDo recheck the live grid.
            int end=line.Text.IndexOf('%'),start=end;
            while(start>0 && char.IsDigit(line.Text[start-1])) start--;
            int percent=0;
            if(start>=0 && !int.TryParse(line.Text.Substring(start,end-start),out percent)) return;
            var values=new CompanionLines.Values { N=percent };
            string cue="power.low";
            var lines=CompanionLines.Find(ref cue);
            if(lines==null || !lines.Any(raw=>CompanionLines.Format(raw,values)==line.Text))
            {
                cue="power.out";
                lines=CompanionLines.Find(ref cue);
                if(lines==null || !lines.Any(raw=>CompanionLines.Format(raw,values)==line.Text)) return;
            }
            var planet=GameMain.localPlanet;
            var f=planet==null ? null : planet.factory;
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null) return;
            PowerNetwork grid=null;
            for(int i=1;i<ps.netCursor && i<ps.netPool.Length;i++)
            {
                var g=ps.netPool[i];
                if(g!=null && g.id==i && g.consumers!=null && (grid==null || g.consumers.Count>grid.consumers.Count)) grid=g;
            }
            if(grid==null || grid.consumerRatio>=.97) return;
            if(!voice.Showing && !voice.Deferred("later/power",time))
            {
                var q=new CompanionVoice.Question { Text=line.Text,At=time,Cue=cue,Subject="later/power",
                    Grid=grid.id,Factory=f,Asked=GameMain.gameTick };
                if(CanDo("power",q))
                {
                    var replies=lines.Select(CompanionLines.Answers).FirstOrDefault(r=>r!=null && r.Any(a=>a.Action=="power"));
                    if(replies!=null)
                    {
                        q.Options.AddRange(replies);
                        voice.Open=q;
                        voice.RefreshButtons(time);
                    }
                }
            }
            Debug.Log("DSP Layout Planner site search: help warning cue="+cue+" grid="+grid.id+
                " powerButton="+(voice.Showing && voice.Open.Buttons.Any(a=>a.Action=="power")));
        }

        private bool CanDo(string action,CompanionVoice.Question q)
        {
            if(npc==null || npc.World!=GameMain.data) return false;
            if(action=="inspect") return InspectionSite()!=null && (q==null || q.Cue!="inspect.hint" || q.Factory==InspectionSite());
            if(q!=null && q.Finding!=null)
            {
                if(results==null || q.Factory!=InspectionSite() || !results.Rows.Contains(q.Finding) ||
                    q.Finding.Question!=q || q.Finding.Retire) return false;
                if(action=="show") return true;
                // During the initial wording check this row is just opening its question.
                if(action=="link" && q.Finding.Reported && voice.Open!=q && !(open && page==0)) return false;
                if(action!=q.Finding.Favour || !SamePlanet() || q.ValidTarget==null || q.Requote ||
                    !q.Finding.Target(q.Factory,q.Finding.First.Id) ||
                    npc.Body.package==null || npc.Body.package.grids==null || q.Factory.factoryStorage==null ||
                    q.Factory.factoryStorage.storagePool==null) return false;
            }
            else if(action=="show") return false;
            if(q!=null && q.Cue=="hint.drain") return q.Drain!=null && (action=="share" || action=="keep");
            var human=GameMain.mainPlayer;
            switch(action)
            {
                case "": case "later": return true;
                case "give": return SamePlanet() && npc.Waiting && q.Item>0 && q.Item==npc.WaitingItem &&
                    voice.Remaining(npc)>0 && human.package!=null && human.package.GetItemCount(q.Item)>0 &&
                    (InReach(human) || CannotCome()==null) && Companion.Room(npc.Body.package,q.Item,1,true)>0;
                case "along": return npc.Across && !npc.AlongPending && !npc.OtherStar();
                case "home": return npc.Visiting && !npc.GoingHome;
                case "come": case "follow": return npc.Across ? !npc.AlongPending && !npc.OtherStar() : CannotCome()==null;
                case "work": return npc.Escort!=null || !npc.Finished;
                case "rest": return npc.Escort==null || npc.BuildStatus!=null;
                case "trade": return SamePlanet() && (InReach(human) || npc.Escort!=null || CannotCome()==null);
                case "goal": return true;
                case "tech": return !InMap();
                case "pick": return npc.PickTech(false)>0;
                case "sphere": return GameMain.history!=null && GameMain.history.dysonSphereSystemUnlocked && !InMap();
                case "keep": case "restore": return SamePlanet() && npc.Removal(q,null);
                case "build": case "link": case "fuel": case "drones": case "power": return npc.RequestHelp(action,q,false);
                case "mark": return marker.Value!=Marker.Always;
                case "quiet": return chatter.Value>CompanionVoice.Amount.Little;
                default: return false;
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool InMap()
        {
            var root=UIRoot.instance;
            return (object)root!=null && (object)root.uiGame!=null && root.uiGame.inZScreen;
        }
        private bool Execute(string action,CompanionVoice.Question q)
        {
            string price=q==null ? null : q.Cost;
            if(!CanDo(action,q) || q!=null && q.Finding!=null && action!="show" && (price==null || price!=q.Cost)) return false;
            if(action=="inspect") return InspectFactory(false);
            if(action=="show") return ShowInspection(q.Finding);
            npc.ActivityAlong();
            if(q!=null && q.Cue=="hint.drain") return action=="keep" ? npc.KeepDrain(q) : SamePlanet() && npc.Drain(q,action);
            if((action=="along" || action=="come" || action=="follow") && npc.Across)
            { npc.AskAlong(); return true; }
            if((action=="home" || action=="work") && npc.AlongPending)
            { npc.WorkAlong(q!=null && q.Cue=="along.wait" ? "home" : action); return true; }
            if(npc.BuildStatus!=null && (action=="come" || action=="work" || action=="rest" || action=="follow" ||
                (action=="trade" || action=="give") && !InReach(GameMain.mainPlayer)))
            {
                Debug.Log("DSP Layout Planner site search: help build interrupt action="+action);
                npc.StopBuild();
            }
            switch(action)
            {
                case "give":
                    if(InReach(GameMain.mainPlayer)) return Trade(true,q.Item,voice.Remaining(npc),false)>0;
                    npc.StartEscort("come","give");
                    npc.CollectItem=q.Item; npc.CollectCount=voice.Remaining(npc); break;
                case "come": case "follow": npc.StartEscort(action,"request"); break;
                case "work":
                    npc.EndEscort("work");
                    if(!npc.Running && !npc.Finished) npc.SetRunning(true,"작업을 재개합니다.");
                    break;
                case "rest":
                    if(npc.Running && !npc.Finished) { npc.SetRunning(false,"작업을 일시 정지했습니다."); EndFlight(); }
                    break;
                case "trade":
                    if(!InReach(GameMain.mainPlayer) && npc.Escort==null) npc.StartEscort("come","trade");
                    if(q!=null && q.Cue=="help.return.build") { taking=true; trading.Clear(); }
                    OpenPage(5); break;
                case "goal": OpenPage(1); break;
                case "tech": case "sphere":
                    var ui=UIRoot.instance==null ? null : UIRoot.instance.uiGame;
                    if(ui==null || ui.inZScreen || ui.techTree==null || ui.dysonEditor==null) return false;
                    if(action=="tech")
                    {
                        if(!ui.techTree.active) ui.On_T_Switch();
                        return ui.techTree.active;
                    }
                    if(!ui.dysonEditor.active) ui.On_Y_Switch();
                    return ui.dysonEditor.active;
                case "pick": return npc.PickTech(true)>0;
                case "keep": case "restore": return npc.Removal(q,action);
                case "build": case "link": case "fuel": case "drones": case "power": return npc.RequestHelp(action,q,true);
                case "mark": SwitchMarker(); break;
                case "quiet": chatter.Value--; break;
            }
            return true;
        }
        private bool Answer(CompanionVoice.Question q,CompanionLines.Reply reply)
        {
            float time=Time.unscaledTime;
            string shown=q==null ? null : q.Cost;
            if(q==null || voice.Open!=q || !voice.RefreshButtons(time) || voice.Open!=q ||
                q.Finding!=null && reply.Action!="show" && shown!=q.Cost ||
                !q.Buttons.Contains(reply) && (q.Finding==null || !q.Options.Contains(reply))) return false;
            bool done=false;
            try
            {
                if(reply.Action=="inspect" && CanDo("inspect",q))
                {
                    voice.Answered(reply,time); hitCount=0;
                    return done=Execute(reply.Action,q);
                }
                done=q.Buttons.Contains(reply) && Execute(reply.Action,q);
                if(!done && (reply.Action=="trade" || reply.Action=="give" || reply.Action=="come" ||
                    reply.Action=="follow" || reply.Action=="build" || reply.Action=="fuel" || reply.Action=="link" ||
                    reply.Action=="power" || reply.Action=="drones" || reply.Action=="restore" || reply.Action=="share" ||
                    reply.Action=="keep" && q.Cue!="hint.drain") &&
                    npc.AwayNote(true)!=null)
                {
                    voice.Open=null;
                    voice.Say("say.away",name:npc.AwayNote(true));
                    hitCount=0; nextActivity=0;
                    return false;
                }
                if(!done && q.Finding!=null)
                {
                    voice.RefuseInspection(reply,time);
                    hitCount=0; nextActivity=0;
                    Debug.Log("DSP Layout Planner site search: inspect stale action="+reply.Action+" cost="+q.Cost);
                }
                if(!done && q.Cue=="hint.drain")
                {
                    voice.RefuseDrain(reply,time);
                    hitCount=0; nextActivity=0;
                }
                if(done) { voice.Answered(reply,time); hitCount=0; nextActivity=0; }
                return done;
            }
            finally
            {
                Debug.Log("DSP Layout Planner site search: answer cue="+q.Cue+" label="+reply.Label+" action="+reply.Action+" done="+done);
            }
        }
        internal static string Test(string command,int item,int count)
        {
            var p=instance;
            if(p==null || p.voice==null || p.npc==null || p.npc.World!=GameMain.data) return "no companion";
            try
            {
                p.nextActivity=0;
                if(command=="inspect") return p.InspectFactory(true) ? "ok" : "unavailable";
                if(command=="build") return p.Execute("build",null) ? "ok" : "unavailable";
                if(command=="give" || command=="take") return "moved "+p.Trade(command=="give",item,count<=0 ? int.MaxValue : count,false);
                if(command=="along" && p.npc.Across) command="follow";
                if(command=="along" || command=="home") return p.Execute(command,null) ? "ok" : "unavailable";
                if(command=="come" || command=="follow" || command=="work")
                {
                    if(command=="work" && !p.CanResume()) return "already working";
                    string reason=command=="work" ? null : p.npc.Across ?
                        (p.npc.OtherStar() ? "다른 항성계에는 갈 수 없어" : null) : p.CannotCome();
                    p.Talk(command); return reason ?? "ok";
                }
                if(command=="answer")
                {
                    if(!p.voice.RefreshButtons(Time.unscaledTime) || count<0 || count>=p.voice.Open.Buttons.Count) return "unavailable";
                    return p.Answer(p.voice.Open,p.voice.Open.Buttons[count]) ? "ok" : "unavailable";
                }
                if(command=="mark") { p.SwitchMarker(); return p.marker.Value.ToString(); }
                if(command=="name") { p.ReadName(); return NameText; }
                if(command!=null && command.StartsWith("ask:",StringComparison.Ordinal))
                {
                    if(!p.voice.Force(command.Substring(4),item,count,Time.unscaledTime)) return "unavailable";
                    var q=p.voice.Open;
                    return p.voice.Showing ? q.Text+" ("+q.Buttons.Count+")" : "spoken";
                }
                return "unknown";
            }
            catch(Exception ex) { CompanionVoice.Fail(ex); return ex.Message; }
        }

        private string TradeDistance()
        {
            string away=npc==null ? null : npc.AwayNote(false);
            return away==null ? "같은 행성에서 동료와 30m 이내에 있어야 합니다." : away+" · 같은 행성 30m 이내에서 거래 가능";
        }
        private void Give()
        {
            if(!InReach(GameMain.mainPlayer))
            {
                string away=npc.AwayNote(true);
                if(away!=null) voice.Say("say.away",name:away);
                else voice.Say("give.far",need,remaining);
                message=TradeDistance(); return;
            }
            int n=Math.Min(remaining,voice.Remaining(npc));
            if(need<=0 || npc.WaitingItem!=need || n<=0) { voice.Say("give.useless"); return; }
            Trade(true,need,n,false);
        }
        private int Trade(bool give,int item,int count,bool hand)
        {
            var human=GameMain.mainPlayer;
            if(item<=0 || count<=0 || !InReach(human))
            {
                message=TradeDistance();
                return 0;
            }
            if(give && !hand && (human.package==null || human.package.GetItemCount(item)==0))
            { message="플레이어 가방에 해당 물품이 없습니다."; voice.Say("give.none",item); return 0; }
            int wanted=npc.Waiting && npc.WaitingItem==item ? voice.Remaining(npc) : 0;
            int moved=npc.Exchange(human,give,hand,item,count);
            if(give && wanted>0 && moved>0) voice.Given(npc,moved);
            if(give && moved==0) voice.Say("give.full",item);
            else if(give && wanted>0) voice.Say(moved>=wanted ? "give.needed" : "give.thanks",item,moved);
            message=moved>0 ? (give ? "전달 " : "수령 ")+moved+"개" :
                give ? "동료 가방에 빈칸이 20% 이상 남아야 합니다." : "수령 가능한 수량과 가방 공간을 확인하세요.";
            Debug.Log("DSP Layout Planner site search: trade "+(give ? "give" : "take")+" item="+item+" n="+moved);
            nextActivity=0;
            return moved;
        }
        private sealed class StockRow
        {
            internal int Id,Count,Free;
            internal Texture Icon;
            internal readonly GUIContent Title=new GUIContent(),Info=new GUIContent();
        }
        private bool taking;
        private readonly List<StockRow> trading=new List<StockRow>();
        private readonly Dictionary<int,StockRow> quoteRows=new Dictionary<int,StockRow>();
        private void QuoteTrade()
        {
            trading.Clear(); quoteRows.Clear();
            var human=GameMain.mainPlayer;
            if(!InReach(human)) return;
            var bag=taking ? npc.Body.package : human.package;
            if(bag==null || bag.grids==null) return;
            foreach(var g in bag.grids)
            {
                if(g.itemId<=0 || g.count<=0) continue;
                StockRow row;
                if(!quoteRows.TryGetValue(g.itemId,out row))
                {
                    var proto=LDB.items.Select(g.itemId);
                    if(proto==null) continue;
                    row=new StockRow { Id=g.itemId,Icon=proto.iconSprite==null ? null : proto.iconSprite.texture };
                    row.Title.text=proto.name;
                    quoteRows[g.itemId]=row;
                    if(!taking && g.itemId==need && remaining>0) trading.Insert(0,row); else trading.Add(row);
                }
                row.Count+=g.count;
            }
            foreach(var r in trading)
            {
                r.Free=taking ? Math.Min(npc.Available(r.Id),r.Count) : r.Count;
                r.Info.text=r.Count.ToString("N0")+"개"+(r.Free<r.Count ? " · 작업에 사용 중 "+(r.Count-r.Free) :
                    !taking && need==r.Id && remaining>0 ? " · 필요" : "");
            }
        }
        private void TradePage()
        {
            for(int i=0;i<2;i++) if(Button(10+i*186,3,179,i==0 ? "주기" : "받기",taking==(i==1)))
            {
                taking=i==1; trading.Clear(); pageScroll=Vector2.zero; nextActivity=0;
            }
            if(!InReach(GameMain.mainPlayer))
            {
                GUI.Label(new Rect(10,45,368,45),C(TradeDistance()),detail);
                GUI.enabled=CannotCome()==null && npc.Escort!="come";
                if(Button(10,94,366,npc.Escort=="come" ? "합류 중" : "불러서 주고받기")) pending=()=>Talk("come");
                GUI.enabled=true; return;
            }
            GUI.Label(new Rect(10,39,370,34),C(taking ? "작업에 필요한 수량을 제외하고 받습니다." :
                "전달 후 동료 가방에 빈칸이 20% 이상 남아야 합니다."),muted);
            if(trading.Count==0) GUI.Label(new Rect(10,78,366,32),C("가방이 비어 있습니다."),detail);
            for(int i=0;i<trading.Count;i++)
            {
                float y=76+52*i;
                if(y+52<pageScroll.y-noticeHeight || y>pageScroll.y+panel.height) continue;
                var row=trading[i];
                if(row.Icon!=null) GUI.DrawTexture(new Rect(9,y+8,32,32),row.Icon,ScaleMode.ScaleToFit);
                GUI.Label(new Rect(48,y,184,25),row.Title,status);
                GUI.Label(new Rect(48,y+22,193,23),row.Info,row.Free<row.Count ? muted : row.Id==need && !taking ? accent : detail);
                GUI.enabled=row.Free>0;
                int n=Button(237,y+8,43,"10") ? 10 : Button(284,y+8,46,"100") ? 100 : Button(334,y+8,50,"전부") ? row.Free : 0;
                if(n>0)
                {
                    bool give=!taking;
                    pending=()=>Trade(give,row.Id,Math.Min(row.Free,n),false);
                }
                GUI.enabled=true;
            }
        }

        private static GUIContent[] Rows(int size)
        {
            var rows=new GUIContent[size];
            for(int i=0;i<size;i++) rows[i]=new GUIContent();
            return rows;
        }
        private GUIContent C(string label)
        {
            GUIContent text;
            if(!captions.TryGetValue(label,out text)) captions[label]=text=new GUIContent(label);
            return text;
        }

        private static Texture2D Round(Color color)
        {
            var tex=new Texture2D(24,24,TextureFormat.RGBA32,false);
            tex.wrapMode=TextureWrapMode.Clamp;
            for(int y=0;y<24;y++) for(int x=0;x<24;x++)
            {
                float dx=Math.Max(0,Math.Abs(x-11.5f)-2),dy=Math.Max(0,Math.Abs(y-11.5f)-2);
                var c=color;
                c.a*=Mathf.Clamp01(10-Mathf.Sqrt(dx*dx+dy*dy));
                tex.SetPixel(x,y,c);
            }
            tex.Apply();
            return tex;
        }
        private static GUIStyle Surface(Texture2D texture)
        {
            var style=new GUIStyle { border=new RectOffset(11,11,11,11),padding=new RectOffset(),margin=new RectOffset() };
            style.normal.background=texture;
            return style;
        }
        private GUIStyle TextStyle(int size,Color color,bool bold)
        {
            var style=new GUIStyle(skin.label) { font=font,fontSize=size,wordWrap=true,richText=false,
                padding=new RectOffset(),alignment=TextAnchor.MiddleLeft,fontStyle=bold ? FontStyle.Bold : FontStyle.Normal };
            style.normal.textColor=style.hover.textColor=color;
            return style;
        }
        private void CreateSkin()
        {
            skin=Instantiate(GUI.skin);
            font=Font.CreateDynamicFontFromOSFont(new[]{"Malgun Gothic","Arial"},15);
            skin.font=font;
            background=Round(new Color(.025f,.075f,.102f,.96f));
            inset=Round(new Color(.068f,.14f,.167f,.94f));
            button=Round(new Color(.115f,.222f,.249f,.96f));
            highlight=Round(new Color(.077f,.32f,.219f,.99f));
            tail=new Texture2D(16,8,TextureFormat.RGBA32,false);
            for(int y=0;y<8;y++) for(int x=0;x<16;x++)
                tail.SetPixel(x,y,Math.Abs(x-7.5f)<=y+.5f ? new Color(.025f,.075f,.102f,.96f) : Color.clear);
            tail.Apply();
            skin.window=Surface(background);
            skin.window.onNormal.background=background;
            skin.window.onHover.background=skin.window.hover.background=background;
            skin.button=Surface(button);
            skin.button.hover.background=skin.button.active.background=highlight;
            skin.button.clipping=TextClipping.Clip;
            skin.button.font=font; skin.button.fontSize=14; skin.button.richText=false;
            skin.button.alignment=TextAnchor.MiddleCenter;
            skin.button.normal.textColor=skin.button.hover.textColor=skin.button.active.textColor=Color.white;
            skin.textField.fontSize=14;
            skin.textField.padding=new RectOffset(7,7,4,4);
            card=Surface(inset);
            selected=new GUIStyle(skin.button);
            selected.normal.background=highlight;
            selected.normal.textColor=new Color(.72f,1,.79f);
            detail=TextStyle(14,new Color(.88f,.94f,.94f),false);
            titleSmall=TextStyle(11,Color.white,true);
            muted=TextStyle(13,new Color(.67f,.79f,.8f),false);
            accent=TextStyle(14,green,true);
            large=TextStyle(18,Color.white,true);
            amber=TextStyle(14,new Color(1,.77f,.39f),false);
            chip=new GUIStyle(selected) { fontSize=13 };
            answerStyle=new GUIStyle(skin.button) { fontSize=12 };
            answerOn=new GUIStyle(selected) { fontSize=12 };
            status=new GUIStyle(detail) { clipping=TextClipping.Clip,wordWrap=false };
            activityStyle=new GUIStyle(status) { alignment=TextAnchor.MiddleCenter,fontStyle=FontStyle.Bold };
            activityStyle.normal.background=background;
            activityStyle.border=skin.window.border;
            balloon=new GUIStyle(large) { fontSize=15,alignment=TextAnchor.MiddleCenter,padding=new RectOffset(12,12,8,8),
                border=skin.window.border };
            balloon.normal.background=background;
        }

        private static string Bearing(Vector3 from,Vector3 to)
        {
            Vector3 up=from.normalized,east=Vector3.Cross(Vector3.up,up).normalized;
            Vector3 north=Vector3.Cross(up,east);
            float angle=Mathf.Atan2(Vector3.Dot(to,east),Vector3.Dot(to,north))*Mathf.Rad2Deg;
            return Compass[(Mathf.RoundToInt(angle/45)+8)%8];
        }

        // Leave the original job status intact for the planner and voice classifier.
        private static string DisplayText(string text)
        {
            if(string.IsNullOrEmpty(text)) return text;
            return text.Replace("자재를 다시 준비할게","자재 재준비 중")
                .Replace(" 만들 준비를 다시 할게"," 제작 재준비 중")
                .Replace("생산에 필요한 재료를 다시 확인할게","생산 자재 재확인 중")
                .Replace("주변 건설이 끝나면 다시 확인할게요.","주변 건설 완료 후 다시 확인합니다.")
                .Replace("다른 행성에서 공격이 잦아들길 기다려","다른 행성의 공격 종료 대기");
        }
        private void RefreshActivity()
        {
            float time=Time.unscaledTime;
            nextActivity=time+.25f;
            if(npc!=null && npc.SkippedOverlap && message.Length==0)
                notice.text="기존 설비와 겹치는 위치는 제외했습니다.";
            else notice.text=DisplayText(message);
            if(open)
            {
                string warning=SaveNotice;
                if(!string.IsNullOrEmpty(warning))
                {
                    string note=warning;
                    notice.text=string.IsNullOrEmpty(notice.text) ? note : notice.text+"\n"+note;
                }
            }
            noticeHeight=string.IsNullOrEmpty(notice.text) ? 0 : (amber.CalcHeight(notice,368)+6)+12;
            if(npc==null) { contentHeight=106+noticeHeight; return; }
            var human=GameMain.mainPlayer;
            var body=npc.Body;
            var p=body==null || body.planetData==null ? npc.World.galaxy.PlanetById(npc.Planet) : body.planetData;
            bool same=human!=null && p!=null && p==human.planetData && !npc.Offscreen;
            bool visible=same && body!=null && body.planetData==p;
            int metres=visible ? Mathf.RoundToInt((body.position-human.position).magnitude) : 0;
            if(results!=null && open && page==0)
                for(int i=0;i<results.Rows.Count;i++)
                {
                    var row=results.Rows[i];
                    var s=row.First;
                    if(row.Remaining==0)
                    {
                        row.Offer=false;
                        findings[i].text=CompanionActivity.ItemName(s.Proto)+" · "+InspectionPlace(s.At)+
                            "\n"+CompanionActivity.ItemName(s.Item)+" 운송 중";
                        continue;
                    }
                    row.Offer=row.Question!=null && row.Favour!=null && CanDo(row.Favour,row.Question);
                    findings[i].text=CompanionActivity.ItemName(s.Proto)+" "+row.Remaining+"대 · "+InspectionPlace(s.At)+
                        "\n"+(s.Cause=="hydrogen" ? "수소 소비 분당 "+row.Rate+" · 전력 여유\n동료 생산 라인 수소 대기" :
                            InspectionReason(s))+(row.Offer ? "\n"+row.Question.Cost : "");
                }
            if(time<markUntil) inspectionPin.text="점검 위치 · "+InspectionPlace(marked);
            voice.RefreshButtons(time);
            nowText.text=npc.BuildStatus ?? npc.PowerStatus ?? (npc.Helping!=null ? (npc.Helping=="fuel" ? "발전기 연료 지원" :
                npc.Helping=="drones" ? "물류 드론 지원" : npc.HelpNeedsLine ? "전력망 지원 · 필요한 부품의 생산 라인부터 건설 중" : "전력망 지원") :
                npc.AlongPending ? npc.AlongStatus :
                npc.Escort!=null ? (npc.Escort=="follow" ? "플레이어 동행" : npc.NearPlayer ? "근처 대기" : "플레이어에게 이동")+
                " · 공장 작업 일시 정지" : body==null ? "준비 중" : CompanionActivity.Current(npc));
            RefreshPin();
            activity.text=metres>60 ? NameText+" · "+metres+"m" : NameText+"  ·  "+nowText.text;
            if(activityStyle.CalcSize(activity).x>376)
            {
                int len=nowText.text.Length;
                while(len>1 && activityStyle.CalcSize(activity).x>376)
                    activity.text=NameText+" · "+nowText.text.Substring(0,--len)+"…";
            }
            activityWidth=Math.Min(400,Mathf.Ceil(activityStyle.CalcSize(activity).x)+24);
            float alpha;
            bubbleLine=voice.Current(time,out alpha) ?? "";
            bubble.text=bubbleLine;
            bubbleWidth=Math.Min(Screen.width/Scale-10,Math.Min(300,Math.Max(72,balloon.CalcSize(bubble).x+6)));
            if(bubbleLine.Length>0 && balloon.CalcSize(bubble).x+4>bubbleWidth)
                bubble.text=WrapBubble(bubbleLine,bubbleWidth);
            bubbleHeight=Math.Max(38,(balloon.CalcHeight(bubble,bubbleWidth)+6));
            for(int i=0;i<3;i++) radioHistory[i]=radio[i] ? feedAt[i] : -100;
            int count=0;
            for(int i=voice.Log.Count-1;i>=0 && count<3;i--)
            {
                var line=voice.Log[i];
                if(line.Human) continue;
                if(time-line.At>(count==0 && voice.Showing ? 15 : 8)) break;
                radio[count]=radioHistory[0]==line.At || radioHistory[1]==line.At || radioHistory[2]==line.At;
                feedAt[count]=line.At; feed[count].text=NameText+"  ·  "+line.Text;
                feedRows[count]=Math.Max(22,(detail.CalcHeight(feed[count],364)+6));
                count++;
            }
            for(int i=count;i<3;i++) feedAt[i]=-100;
            if(!open) return;
            string trouble=Trouble;
            hasTrouble=!string.IsNullOrEmpty(trouble);
            var trip=Trip;
            showTrip=npc.Running && (trip!=null || npc.Following) && !hasTrouble;
            sideJob=ReturnsToSphere;
            if(page==2)
            {
                if(take==null) BindTaking();
                takeIndex=(int)take.Value;
            }
            need=npc.Waiting ? npc.WaitingItem : 0;
            remaining=voice.Remaining(npc);
            string item=CompanionActivity.ItemName(need);
            canGive=InReach(human) && remaining>0 && item!=null;
            missing.text=remaining>0 ? (item ?? "자재")+" "+remaining.ToString("N0")+"개 부족" : "";
            if(remaining>0) missing.text+=!canGive ? " · 전달 거리 30m 이내" :
                human.package!=null && human.package.GetItemCount(need)>0 ? " · 플레이어 보유" : " · 플레이어 미보유";
            missingHeight=remaining>0 ? Math.Max(30,(detail.CalcHeight(missing,270)+6)+4) : 22;
            state.text=npc.Escort!=null ? npc.Escort=="follow" ? "동행 중" : npc.NearPlayer ? "대기 중" : "합류 중" : !same ? "다른 행성" : npc.Finished ? "목표 완료" : !npc.Running ? "휴식 중" : npc.Waiting ? "자재 대기" : "작업 중";
            location.text=(p==null ? "우주" : p.displayName)+"   ·   "+(visible ? metres+"m  "+Bearing(human.position,body.position) :
                same ? "착륙 대기" : "다른 행성");
            if(hasTrouble)
            {
                long seconds=Math.Max(0,RetryAt-GameMain.gameTick+59)/60;
                state.text="문제 발생";
                nowText.text=trouble.Contains("광석") ? "광석 인수 중단" :
                    trouble.Contains("자재") ? "자재 조달 중단" :
                    trouble.Contains("저장") ? "작업 기록 불러오기 실패" : "작업 중단";
                location.text=seconds>0 ? seconds+"초 후 다시 시도합니다." : "확인 후 계속을 누르세요.";
            }
            else if(showTrip && npc.Following)
            {
                var target=npc.Destination;
                long secs=(npc.FollowLeft+59)/60;
                state.text=npc.Running || npc.Finished ? "합류 중" : "휴식 중";
                nowText.text=(target==null ? "다른 행성" : target.displayName)+" 쪽으로 합류";
                location.text=npc.FollowLeft==0 ? npc.Status!=null && npc.Status.Contains("추진기") ?
                    "드라이브 엔진 준비 대기" : "착륙 지점 확인 중" : "남은 비행 "+secs/60+"분 "+secs%60+"초";
                tripShare=npc.FollowShare;
            }
            else if(showTrip)
            {
                state.text=trip.Stage==1 ? "현지 작업" : "비행 중";
                long seconds=(trip.RemainingTicks+59)/60;
                string target=trip.TargetPlanet==null ? "다른 행성" : trip.TargetPlanet.displayName;
                string purpose=CompanionActivity.ItemName(trip.Purpose) ?? "자재";
                nowText.text=target+" · "+purpose;
                location.text=(trip.Stage==0 ? "가는 중" : trip.Stage==1 ? "현지에서 작업 중" : "돌아오는 중")+
                    "  ·  남은 비행 "+(seconds/60)+"분 "+(seconds%60)+"초";
                tripShare=trip.Share;
            }
            if(npc.AlongPending && !hasTrouble)
            {
                state.text=!npc.Visiting ? "합류 대기" : !npc.Running ? "휴식 중" : npc.Waiting ? "연료 대기" :
                    npc.HomeFlight ? "복귀 중" : npc.Following ? "합류 중" : npc.GoingHome ? "복귀 중" : "동행 중";
                if(npc.Following && npc.Destination!=null)
                    nowText.text=npc.Destination.displayName+" · "+npc.AlongStatus;
            }
            string requestWait=npc.RequestWait;
            if(!hasTrouble && requestWait!=null)
            {
                nowText.text=requestWait;
                location.text="동료 복귀 대기";
            }
            goal.text=npc.Visiting ? "다이슨 스피어 한 겹 완공 및 발전" : GoalLabel();
            sideHeight=0;
            if(sideJob)
            {
                sideText.text=npc.Visiting ? "본진 작업 대기 중" : "스피어 건설 보류 중 · 현재 목표 "+goal.text+".";
                sideHeight=(detail.CalcHeight(sideText,364)+6)+50;
            }
            else if(npc.RequestLabel!=null)
            {
                sideText.text=npc.RequestLabel;
                sideHeight=detail.CalcHeight(sideText,270)+16;
                sideHeight=Math.Max(48,sideHeight);
            }
            progress=voice.Percent; steps=voice.Steps;
            bool assigned=npc.SphereOrder || npc.Goal!=CompanionGoal.Automatic;
            percent.text=assigned || npc.Visiting ? progress+"%" : "";
            if(assigned && !npc.Finished && npc.Running)
                goal.text+="\n"+(npc.SphereOrder ? steps<1 ? "전력망 연결" : steps<6 ?
                    Stages[steps]+" 큐브 생산" : steps<7 ? "로켓 발사 준비" : steps<8 ? "골조 및 외피 건설" : "스피어 완공 확인 중" :
                    npc.Goal==CompanionGoal.Supply ? "물품 확보 및 플레이어에게 전달" :
                    npc.Goal==CompanionGoal.Research ? "연구소 큐브 공급 및 연구" : "설비 건설 및 생산 확인");
            if(!showTrip && !hasTrouble && requestWait==null)
            {
                string where=p==null ? "우주" : p.displayName;
                location.text=where+"  ·  "+(visible ? Bearing(human.position,body.position)+" "+metres+"m" :
                    same ? "합류 대기" : "다른 행성");
            }
            locationHeight=Math.Max(21,(detail.CalcHeight(location,364)+6));
            nowHeight=Math.Max(26,(large.CalcHeight(nowText,364)+6));
            goalHeight=Math.Max(22,(detail.CalcHeight(goal,308)+6));
            sharedHeight=0;
            togetherCount=0;
            foreach(string s in npc.Together()) if(!string.IsNullOrEmpty(s))
            {
                together[togetherCount].text=s;
                sharedHeight+=togetherRows[togetherCount]=Math.Max(22,(detail.CalcHeight(together[togetherCount],364)+6)+3);
                togetherCount++;
                if(togetherCount==4) break;
            }
            conversationCount=Math.Min(6,voice.Log.Count);
            chatHeight=0;
            for(int i=0;i<conversationCount;i++)
            {
                var line=voice.Log[voice.Log.Count-conversationCount+i];
                conversation[i].text=(line.Human ? "나     " : NameText+"  ")+line.Text;
                chatRows[i]=Math.Max(22,(detail.CalcHeight(conversation[i],364)+6)+3);
                chatHeight+=chatRows[i];
            }
            if(conversationCount==0) chatHeight=22;
            rawHeight=0;
            if(developer.Value && page==4)
            {
                raw.text=npc.Status+"\n"+npc.Trouble+"\n"+npc.RevampStatus+"\n"+npc.MatrixStatus;
                if(body!=null && body.package!=null)
                {
                    var bag=body.package;
                    int used=0;
                    for(int i=0;i<bag.size;i++) if(bag.grids[i].count>0) used++;
                    raw.text+="\n가방 "+used+" / "+bag.size+"\n"+Companion.FuelStatus(body.mecha==null ? null : body.mecha.reactorStorage);
                }
                raw.text+="\n"+npc.Support.Note+"\n"+npc.RemoteError;
                raw.text=DisplayText(raw.text);
                rawHeight=(detail.CalcHeight(raw,364)+6)+20;
            }
            questionHeight=0;
            if(page==0 && voice.Open!=null && voice.Open.Buttons.Count!=0)
            {
                questionText.text=voice.Open.Text;
                questionHeight=detail.CalcHeight(questionText,364)+52;
            }
            if(page==5 && !Input.GetMouseButton(0)) QuoteTrade();
            contentHeight=page==5 ? Math.Max(145,80+52*trading.Count) : page==1 ? (confirming ? 134 : tab==0 ? 238 : tab==1 ? 478 : 438) : page==2 ? (EnemyGround.Active ? 843 : 807) :
                page==3 ? chatHeight+52 : page==4 ? developer.Value ? rawHeight+50 : 108 : NowSize+GoalSize+SharedSize+82+missingHeight+InspectionHeight+300+questionHeight+44;
            contentHeight+=noticeHeight;
        }
        private float NowSize { get { return 84+nowHeight+locationHeight+(showTrip ? 14 : 0); } }
        private float GoalSize { get { return 64+goalHeight+(npc.SphereOrder ? 32 : 0)+sideHeight; } }
        private float SharedSize { get { return 45+Math.Max(22,sharedHeight); } }

        // Repaint publishes only visible rectangles. Update handles clicks.
        private readonly Rect[] hits=new Rect[3];
        private readonly CompanionLines.Reply[] hitOptions=new CompanionLines.Reply[3];
        private CompanionVoice.Question hitQuestion;
        private int hitCount,hitFrame=-10,consumedFrame=-10;
        private bool heldClick;
        private int panelFrame=-1,panelDrag;
        private bool handHover;
        private int handItem,handCount;
        private readonly GUIContent handTip=new GUIContent(),questionText=new GUIContent(),pin=new GUIContent();
        private float questionHeight,pinWidth;
        private static bool InterfaceVisible()
        {
            var root=UIRoot.instance;
            var ui=root==null ? null : root.uiGame;
            return ui!=null && !ui.hideAllUI0 && !ui.hideAllUI1 && !VFInput.inScreenshotMode;
        }
        private static Vector2 Mouse()
        {
            var m=Input.mousePosition;
            return new Vector2(m.x/Scale,(Screen.height-m.y)/Scale);
        }
        private int Hit(Vector2 mouse)
        {
            if(hitCount==0 || hitQuestion!=voice.Open || !voice.Showing || Time.frameCount-hitFrame>1 ||
                Time.unscaledTime>=hitQuestion.At+15 || open && panel.Contains(mouse)) return -1;
            for(int i=0;i<hitCount;i++) if(hits[i].Contains(mouse)) return i;
            return -1;
        }
        private bool Pointing()
        {
            var p=GameMain.mainPlayer;
            if(p==null || p.inhandItemCount<=0 || p.inhandItemId<=0 || UIGame.viewMode!=EViewMode.Normal ||
                p.controller==null || p.controller.actionBuild==null || p.controller.actionBuild.active ||
                p.controller.actionBuild.activeTool!=null || !InReach(p) || GameCamera.main==null ||
                arrivalFrom!=null || npc.Body.transform==null || open && panel.Contains(Mouse())) return false;
            var model=npc.Body.transform;
            var camera=GameCamera.main;
            if(Vector3.Dot(camera.transform.position-model.position,model.up)<-.5f) return false;
            var ray=camera.ScreenPointToRay(Input.mousePosition);
            var delta=model.position+model.up*1.65f-ray.origin;
            float depth=Vector3.Dot(delta,ray.direction);
            return depth>0 && (delta-depth*ray.direction).sqrMagnitude<=3.24f;
        }
        private void Interact()
        {
            bool click=Input.GetMouseButtonDown(0);
            int index=Hit(Mouse());
            handHover=index<0 && (consumedFrame==Time.frameCount || !VFInput.onGUI) && Pointing();
            if(handHover)
            {
                var p=GameMain.mainPlayer;
                if(handItem!=p.inhandItemId || handCount!=p.inhandItemCount)
                {
                    handItem=p.inhandItemId; handCount=p.inhandItemCount;
                    handTip.text="클릭: "+CompanionActivity.ItemName(handItem)+" "+handCount+"개 건네기";
                }
            }
            if(!click || index<0 && !handHover) return;
            consumedFrame=Time.frameCount; heldClick=true;
            VFInput.onGUI=VFInput.onGUIOperate=true;
            VFInput.UseMouseLeft();
            if(index>=0) Answer(hitQuestion,hitOptions[index]);
            else { Trade(true,handItem,handCount,true); handHover=false; }
        }
        private void AnswersAt(float center,float y)
        {
            var q=voice.Open;
            if(q==null || !voice.Showing || q.Buttons.Count==0) return;
            float width=q.Buttons.Count*137;
            float x=Mathf.Clamp(center-width/2,5,Screen.width/Scale-width-5);
            var strip=new Rect(x,y,width,31);
            if(y<0 || strip.yMax>Screen.height/Scale || open && panel.Overlaps(strip)) return;
            hitCount=q.Buttons.Count; hitQuestion=q; hitFrame=Time.frameCount;
            for(int i=0;i<hitCount;i++)
            {
                hitOptions[i]=q.Buttons[i]; hits[i]=new Rect(x+i*137,y,133,30);
                GUI.Label(hits[i],C(hitOptions[i].Label),hits[i].Contains(Mouse()) ? answerOn : answerStyle);
            }
        }
        private PlanetData MarkerPlanet()
        {
            var trip=Trip;
            if(npc.Following) return npc.Destination;
            if(trip!=null && trip.TargetPlanet!=null && trip.Stage!=2) return trip.TargetPlanet;
            return npc.World.galaxy.PlanetById(npc.Planet);
        }
        private VectorLF3 MarkerPosition(PlanetData planet)
        {
            var trip=Trip;
            var a=npc.Following ? npc.FollowOrigin : trip!=null ? npc.World.galaxy.PlanetById(npc.Planet) : null;
            var b=npc.Following ? npc.Destination : trip==null ? null : trip.TargetPlanet;
            if(a==null || b==null) return planet.uPosition;
            double share=npc.Following ? npc.FollowShare : trip.Stage==0 ? trip.Share/.45 : trip.Stage==1 ? 1 : (1-trip.Share)/.45;
            return a.uPosition+(b.uPosition-a.uPosition)*Math.Min(1,Math.Max(0,share));
        }
        private void RefreshPin()
        {
            var planet=MarkerPlanet();
            var p=GameMain.mainPlayer;
            pinWidth=0;
            if(planet==null || p==null || marker.Value==Marker.Off) return;
            bool local=SamePlanet();
            double distance=local ? (p.position-npc.Body.position).magnitude : (MarkerPosition(planet)-p.uPosition).magnitude;
            pin.text=NameText+" · "+(local ? "" : planet.displayName+" · ")+
                (distance>=40000 ? (distance/40000).ToString("0.00")+" AU" : Math.Round(distance).ToString("N0")+"m");
            if(local && distance<=60 && marker.Value==Marker.Always && showActivity.Value &&
                UIGame.viewMode!=EViewMode.Starmap && UIGame.viewMode!=EViewMode.Globe)
            {
                string brief=pin.text;
                pin.text+=" · "+nowText.text;
                if(activityStyle.CalcSize(pin).x>386) pin.text=brief;
            }
            pinWidth=Math.Min(410,activityStyle.CalcSize(pin).x+24);
        }
        // Radio lines of the last frame. The name of the marker moves aside.
        private Rect feedArea;
        private void DrawPin()
        {
            DrawMarker(false);
            if(Time.unscaledTime<markUntil && markedSite!=null && markedSite==InspectionSite()) DrawMarker(true);
        }
        private void DrawMarker(bool inspection)
        {
            var pin=inspection ? inspectionPin : this.pin;
            float pinWidth=inspection ? activityStyle.CalcSize(pin).x+24 : this.pinWidth;
            if(!inspection && marker.Value==Marker.Off || pinWidth<=0) return;
            var planet=inspection ? GameMain.localPlanet : MarkerPlanet();
            var mode=UIGame.viewMode;
            if(planet==null || GameCamera.main==null) return;
            bool map=mode==EViewMode.Starmap,globe=mode==EViewMode.Globe,local=inspection || SamePlanet();
            Vector3 pos;
            bool farSide=false;
            if(map)
            {
                var starmap=UIRoot.instance.uiGame.starmap;
                if(starmap==null || !starmap.isFullOpened) return;
                Vector2 pt;
                Vector3 world=((inspection ? planet.uPosition : MarkerPosition(planet))-starmap.viewTargetUPos)*.00025;
                if(!starmap.WorldPointIntoScreen(world,out pt)) return;
                // IMGUI wants physical screen pixels, before the map's canvas transform.
                pos=starmap.screenCamera.WorldToScreenPoint(world);
            }
            else if(local)
            {
                var b=npc.Body;
                Vector3 world=inspection ? marked : b.position,bearing=world.normalized;
                farSide=Vector3.Dot(GameCamera.main.transform.position-world,bearing)<-.5f;
                pos=GameCamera.main.WorldToScreenPoint(world+bearing*(globe ? 0 : 4.4f));
            }
            else
            {
                Vector3 point=Maths.QInvRotateLF(npc.World.relativeRot,MarkerPosition(planet)-npc.World.relativePos);
                pos=GameCamera.main.WorldToScreenPoint(point);
            }
            float scale=Scale,w=Screen.width/scale,h=Screen.height/scale;
            Vector2 at=new Vector2(pos.x/scale,h-pos.y/scale);
            bool edge=!map && !globe && (farSide || pos.z<=0 || at.x<0 || at.y<0 || at.x>w || at.y>h);
            if(!inspection && !edge && local && !map && !globe && marker.Value==Marker.Far &&
                (npc.Body.position-GameMain.mainPlayer.position).sqrMagnitude<=3600) return;
            Vector2 dir=at-new Vector2(w/2,h/2);
            if(pos.z<0) dir=-dir;
            if(edge)
            {
                if(dir.sqrMagnitude<.01f) dir=Vector2.down;
                dir.Normalize();
                at=new Vector2(w/2,h/2)+dir*Mathf.Min((w/2-22)/Mathf.Max(.001f,Mathf.Abs(dir.x)),
                    (h/2-(dir.y<0 ? 100 : 64))/Mathf.Max(.001f,Mathf.Abs(dir.y)));
            }
            var symbol=new Rect(at.x-11,at.y-11,22,22);
            var rect=new Rect(Mathf.Clamp(at.x-pinWidth/2,5,w-pinWidth-5),at.y<150 ? at.y+14 : at.y-40,pinWidth,26);
            if(!map && rect.x<256 && rect.y<335) rect.x=256;
            if(feedArea.width>0 && feedArea.Overlaps(rect)) rect.x=Mathf.Min(feedArea.xMax+4,w-pinWidth-5);
            if(!map && open && (panel.Overlaps(rect) || panel.Overlaps(symbol))) return;
            GUI.color=new Color(1,1,1,globe && farSide ? .45f : 1);
            if(edge)
            {
                int i=((int)Mathf.Round(Mathf.Atan2(dir.x,-dir.y)*4/Mathf.PI)+8)%8;
                GUI.Label(symbol,C(Arrows[i]),chip);
            }
            else GUI.Label(symbol,C("◆"),chip);
            GUI.Label(rect,pin,activityStyle);
            GUI.color=Color.white;
        }
        private static readonly string[] Arrows={"↑","↗","→","↘","↓","↙","←","↖"};
        private void DrawActivity()
        {
            var body=npc.Body;
            var human=GameMain.mainPlayer;
            if(body==null || arrivalFrom!=null || npc.Following || Trip!=null || npc.Offscreen || activityWidth<=0 ||
                UIGame.viewMode!=EViewMode.Normal && UIGame.viewMode!=EViewMode.Build ||
                human==null || !human.isAlive || human.sailing || GameMain.localPlanet==null ||
                body.planetData!=GameMain.localPlanet || human.planetData!=body.planetData) return;
            var camera=GameCamera.main;
            var model=body.transform;
            if(camera==null || model==null || !model.gameObject.activeInHierarchy) return;
            Vector3 up=model.up,point=model.position;
            float scale=Scale,horizon=Vector3.Dot(camera.transform.position-point,up);
            int width=(int)(Screen.width/scale),height=(int)(Screen.height/scale);
            Rect box;
            if(!CompanionActivity.TryLayout(camera.WorldToScreenPoint(point+up*4.4f)/scale,horizon,width,height,activityWidth,out box) &&
                !CompanionActivity.TryLayout(camera.WorldToScreenPoint(point+up*2f)/scale,horizon,width,height,activityWidth,out box)) return;
            if(open && panel.Overlaps(box)) return;
            if(marker.Value==Marker.Always && (human.position-body.position).sqrMagnitude<=3600)
                box.y-=18;
            if(showActivity.Value && (marker.Value==Marker.Off || marker.Value==Marker.Far &&
                (human.position-body.position).sqrMagnitude<=3600)) GUI.Label(box,activity,activityStyle);
            if((human.position-body.position).sqrMagnitude>3600) return;
            float alpha;
            string line=voice.Current(Time.unscaledTime,out alpha);
            if(line==null || bubbleLine!=line || bubbleWidth>width-8) return;
            float x=Mathf.Clamp(box.center.x-bubbleWidth/2,4,width-bubbleWidth-4);
            var area=new Rect(x,box.y-bubbleHeight-10,bubbleWidth,bubbleHeight);
            bool below=area.y<2 || area.x<256 && area.y<335;
            if(below) area.y=box.yMax+10;
            float extra=voice.Showing ? 36 : 0;
            if(extra>0 && !below) area.y-=extra;
            if(area.y<2 || area.yMax+extra>height-4 || area.x<256 && area.y<335 ||
                open && panel.Overlaps(new Rect(area.x,area.y,area.width,area.height+extra))) return;
            headVisible=true;
            if(!showBubble.Value) { headVisible=false; return; }
            GUI.color=new Color(1,1,1,alpha);
            GUI.Label(area,bubble,balloon);
            AnswersAt(area.center.x,area.yMax+3);
            GUI.DrawTextureWithTexCoords(new Rect(Mathf.Clamp(box.center.x-8,area.x+8,area.xMax-24),
                below ? area.y-8 : area.yMax,16,8),tail,below ? new Rect(0,1,1,-1) : new Rect(0,0,1,1));
        }

        private void Hud()
        {
            var root=UIRoot.instance;
            var ui=root==null ? null : root.uiGame;
            if(ui==null || ui.hideAllUI0 || ui.hideAllUI1) return;
            headVisible=false; hitCount=0;
            DrawPin();
            feedArea=new Rect();
            if(UIGame.viewMode==EViewMode.Starmap) return;
            if(handHover)
            {
                var m=Mouse();
                var tip=new Rect(Mathf.Clamp(m.x+18,4,Screen.width/Scale-308),Mathf.Max(4,m.y-50),304,32);
                if(!open || !panel.Overlaps(tip)) GUI.Label(tip,handTip,activityStyle);
            }
            DrawActivity();
            GUI.color=Color.white;
            if(!showRadio.Value || chatter.Value==CompanionVoice.Amount.Off && !voice.HasAnswer) return;
            float time=Time.unscaledTime;
            float alpha;
            float life=voice.Showing ? 15 : 8;
            if(!headVisible && voice.Current(time,out alpha)!=null && time-feedAt[0]<life) radio[0]=true;
            float y=Screen.height/Scale*2/3;
            for(int j=0;j<3;j++)
            {
                float age=time-feedAt[j];
                if(!radio[j] || chatter.Value==CompanionVoice.Amount.Off && j!=0 || age<0 || age>=(j==0 ? life : 8) || j==0 && headVisible) continue;
                float h=feedRows[j]+14;
                y-=h+4;
                GUI.color=new Color(1,1,1,Mathf.Clamp01(Math.Min(age/.15f,((j==0 ? life : 8)-age)/.6f)));
                if(open && panel.Overlaps(new Rect(5,y,416,h+36))) continue;
                GUI.Label(new Rect(14,y,390,h),GUIContent.none,card);
                GUI.Label(new Rect(26,y+7,364,feedRows[j]),feed[j],detail);
                if(j==0 && voice.Open!=null && voice.Open.At==feedAt[0]) AnswersAt(209,y+h+3);
                feedArea=new Rect(5,y,416,Screen.height/Scale*2/3-y+36);
            }
        }

        private void OnGUI()
        {
            if(!open && !hudActive || CompanionVoice.Paused) return;
            try
            {
                if(!GameMain.isRunning || GameMain.data==null || GameMain.instance==null || GameMain.instance.isMenuDemo || !InterfaceVisible() ||
                    VFInput.inFullscreenGUI && UIGame.viewMode!=EViewMode.Starmap) return;
                bool hud=hudActive && npc!=null && Event.current.type==EventType.Repaint;
                if(!open && !hud) return;
                var previous=GUI.skin;
                var matrix=GUI.matrix;
                var color=GUI.color;
                bool enabled=GUI.enabled;
                int depth=GUI.depth;
                try
                {
                    if(skin==null) CreateSkin();
                    GUI.skin=skin;
                    GUI.depth=-100;
                    float scale=Scale,width=Screen.width/scale,height=Screen.height/scale;
                    GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
                    if(hud) Hud();
                    if(!open || VFInput.inFullscreenGUI) return;
                    GUI.color=Color.white;
                    panel.width=Math.Min(430,width);
                    panel.height=Math.Min(Math.Max(156,contentHeight+64),Math.Max(100,height-106));
                    panel.x=Mathf.Clamp(panel.x,0,width-panel.width);
                    panel.y=Mathf.Clamp(panel.y,0,Math.Max(0,height-panel.height-106));
                    var moved=GUI.Window(702907,panel,Draw,GUIContent.none);
                    if(moved.x!=panel.x || moved.y!=panel.y) savePosition=true;
                    moved.y=Mathf.Clamp(moved.y,0,Math.Max(0,height-moved.height-106));
                    panel=moved;
                }
                finally
                {
                    GUI.skin=previous; GUI.depth=depth; GUI.color=color; GUI.matrix=matrix; GUI.enabled=enabled;
                }
            }
            catch(Exception ex) { CompanionVoice.Fail(ex); }
        }
        private void Card(float y,float h,string title)
        {
            GUI.Label(new Rect(0,y,390,h-7),GUIContent.none,card);
            GUI.Label(new Rect(13,y+8,240,21),C(title),accent);
        }
        private bool Button(float x,float y,float width,string label,bool on=false)
        {
            return GUI.Button(new Rect(x,y,width,30),C(label),on ? selected : skin.button);
        }
        private void Draw(int id)
        {
            try { DrawPanel(); }
            catch(Exception ex) { CompanionVoice.Fail(ex); }
        }
        private void DrawPanel()
        {
            GUI.Label(new Rect(14,8,page==0 ? 142 : 225,34),C(page==0 ? NameText : page==1 ? "목표 선택" : page==2 ? "설정" :
                page==3 ? "최근 대화" : page==5 ? "물건 주고받기" : "개발자 정보"),page==0 && NameText.Length>7 ? titleSmall : large);
            if(npc!=null && page==0)
            {
                GUI.Label(new Rect(157,12,81,26),state,chip);
                if((!npc.Finished || npc.Escort!=null) && (!hasTrouble || RetryAt<=GameMain.gameTick) && Button(244,10,91,npc.Escort!=null ? "동행 종료" : hasTrouble ? "계속" : npc.Running ? "일시 정지" : "다시 시작")) pending=ToggleWork;
            }
            if(page!=0 && Button(248,10,87,"돌아가기")) pending=()=>Navigate(0);
            if(Button(342,10,66,"닫기")) { useGUILayout=open=editing=false; ReleaseKeys(); }
            pageScroll=GUI.BeginScrollView(new Rect(12,51,panel.width-21,panel.height-60),pageScroll,
                new Rect(0,0,390,Math.Max(contentHeight,100)));
            try
            {
                float y=0;
                if(noticeHeight>0)
                {
                    GUI.Label(new Rect(12,y,368,noticeHeight),notice,amber);
                    y+=noticeHeight;
                }
                GUI.BeginGroup(new Rect(0,y,390,Math.Max(100,contentHeight-y)));
                try
                {
                    if(npc==null)
                    {
                        GUI.Label(new Rect(10,4,365,38),C("함께 공장을 건설할 동료를 호출합니다."),detail);
                        if(Button(10,54,366,"동료 부르기",true)) pending=Summon;
                    }
                    else if(page==1) GoalPage();
                    else if(page==2) Settings();
                    else if(page==3) Conversation();
                    else if(page==5) TradePage();
                    else if(page==4 && developer.Value) GUI.Label(new Rect(13,8,364,rawHeight),raw,detail);
                else if(page==4)
                {
                    GUI.Label(new Rect(13,8,364,40),C("개발자 정보를 켜면 작업 기록과 가방을 확인할 수 있습니다."),detail);
                    if(Button(13,54,364,"개발자 정보 켜기")) pending=()=>developer.Value=true;
                }
                    else Overview();
                }
                finally { GUI.EndGroup(); }
            }
            finally { GUI.EndScrollView(); }
            string focus=GUI.GetNameOfFocusedControl();
            editing=page==2 && focus=="companion-name" || page==1 && (focus=="companion-search" || focus=="companion-rate" || focus=="companion-amount");
            GUI.DragWindow(new Rect(0,0,234,45));
        }
        private void Overview()
        {
            float y=0;
            Card(y,NowSize,"하는 일과 위치");
            GUI.Label(new Rect(13,30,364,nowHeight),nowText,large);
            GUI.Label(new Rect(13,32+nowHeight,364,locationHeight),location,detail);
            if(showTrip)
            {
                GUI.color=new Color(.16f,.26f,.29f);
                GUI.DrawTexture(new Rect(13,NowSize-21,364,5),Texture2D.whiteTexture);
                GUI.color=green;
                GUI.DrawTexture(new Rect(13,NowSize-21,364*tripShare,5),Texture2D.whiteTexture);
                GUI.color=Color.white;
            }
            if(Button(13,34+nowHeight+locationHeight,175,"위치 표시",marker.Value==Marker.Always)) SwitchMarker();
            var destination=MarkerPlanet();
            if(destination!=null && destination!=GameMain.localPlanet && Button(198,34+nowHeight+locationHeight,179,"행성 안내"))
                pending=()=>{ var p=GameMain.mainPlayer; if(p!=null && p.navigation!=null) p.navigation.indicatorAstroId=destination.id; };
            y+=NowSize;
            DrawInspection(y);
            y+=InspectionHeight;
            Card(y,GoalSize,"목표");
            GUI.Label(new Rect(13,y+30,308,goalHeight),goal,detail);
            GUI.Label(new Rect(329,y+30,50,goalHeight),percent,accent);
            float bar=y+36+goalHeight;
            GUI.color=new Color(.16f,.26f,.29f);
            GUI.DrawTexture(new Rect(13,bar,364,5),Texture2D.whiteTexture);
            GUI.color=green;
            if(progress>0) GUI.DrawTexture(new Rect(13,bar,3.64f*progress,5),Texture2D.whiteTexture);
            GUI.color=Color.white;
            if(npc.SphereOrder)
                for(int i=0;i<Stages.Length;i++)
                    GUI.Label(new Rect(13+46*i,bar+12,42,24),C(Stages[i]),i==steps ? chip : i<steps ? accent : muted);
            if(sideJob)
            {
                float top=y+GoalSize-sideHeight-13;
                GUI.Label(new Rect(13,top,364,sideHeight-50),sideText,detail);
                if(Button(13,top+sideHeight-43,364,"스피어로 돌아가기")) pending=BackToSphere;
            }
            else if(sideHeight>0)
            {
                float top=y+GoalSize-sideHeight-7;
                GUI.Label(new Rect(13,top,270,sideHeight),sideText,detail);
                if(Button(293,top,84,"요청 취소")) pending=npc.CancelWish;
            }
            y+=GoalSize;
            Card(y,SharedSize,"함께 한 일");
            float row=y+30;
            for(int i=0;i<togetherCount;i++)
            {
                GUI.Label(new Rect(13,row,364,togetherRows[i]),together[i],detail);
                row+=togetherRows[i];
            }
            if(togetherCount==0) GUI.Label(new Rect(13,row,364,22),C("최근 공동 작업 없음"),muted);
            y+=SharedSize;
            Card(y,82+missingHeight,"동료에게 필요한 물건");
            if(remaining>0)
            {
                GUI.Label(new Rect(13,y+30,270,missingHeight),missing,amber);
                if(Button(295,y+30,82,"건네기",true)) pending=Give;
            }
            else GUI.Label(new Rect(13,y+30,364,22),C("필요한 물품 없음"),muted);
            if(Button(13,y+34+missingHeight,364,"물건 주고받기")) pending=()=>Navigate(5);
            y+=82+missingHeight;
            Card(y,300+questionHeight,"말 걸기");
            var q=voice.Open;
            if(questionHeight>0 && q!=null && Time.unscaledTime<q.At+180)
            {
                GUI.Label(new Rect(13,y+32,364,questionHeight-40),questionText,detail);
                for(int j=0;j<q.Buttons.Count;j++)
                {
                    var answer=q.Buttons[j];
                    if(GUI.Button(new Rect(10+124*j,y+questionHeight-4,121,30),C(answer.Label),answerOn))
                        pending=()=>Answer(q,answer);
                }
            }
            y+=questionHeight;
            for(int i=0;i<Topics.Length;i++)
            {
                GUI.enabled=Topics[i]=="inspect" ? CanDo("inspect",null) : i==14 ? CanResume() : i<7 || i>=9 || !npc.Finished && (!hasTrouble || RetryAt<=GameMain.gameTick);
                if(Button(13+i%3*123,y+33+i/3*36,117,TopicLabels[i]))
                {
                    string topic=Topics[i];
                    pending=()=>Talk(topic);
                }
            }
            string reason=npc.BuildReason();
            GUI.enabled=reason==null;
            if(Button(13,y+249,364,"건설 예정 함께 짓기"+(reason==null ? "" : " · "+reason)))
                pending=()=>{ if(!Execute("build",null)) message=npc.BuildReason(); };
            GUI.enabled=true;
            y+=300;
            if(Button(0,y,146,"목표 바꾸기",true)) pending=()=>Navigate(1);
            if(Button(153,y,124,"최근 대화")) pending=()=>Navigate(3);
            if(Button(284,y,106,"설정")) pending=()=>Navigate(2);
        }
        private void Conversation()
        {
            float y=0;
            Card(y,chatHeight+50,"최근 대화");
            y+=32;
            if(conversationCount==0) GUI.Label(new Rect(13,y,364,22),C("최근 대화 없음"),muted);
            for(int i=0;i<conversationCount;i++)
            {
                GUI.Label(new Rect(13,y,364,chatRows[i]),conversation[i],detail);
                y+=chatRows[i];
            }
        }

        private bool Option(int i,string label,GUIContent help,bool value)
        {
            float y=92+i*67+(i>4 ? 45 : 0);
            GUI.Label(new Rect(13,y,282,24),C(label),detail);
            GUI.Label(new Rect(13,y+23,362,i==4 ? 83 : 41),help,muted);
            return Button(303,y,74,value ? "켜짐" : "꺼짐",value) ? !value : value;
        }
        private void Setting(int i,string label,string help,ConfigEntry<bool> value)
        {
            bool next=Option(i,label,C(help),value.Value);
            if(next!=value.Value) value.Value=next;
        }
        private void Settings()
        {
            Card(0,84,"말수");
            for(int i=0;i<4;i++) if(Button(13+92*i,33,87,Levels[i],(int)chatter.Value==i))
                chatter.Value=(CompanionVoice.Amount)i;
            Card(84,567,"");
            Setting(0,"말풍선","동료의 말을 머리 위에 표시합니다.",showBubble);
            Setting(1,"무전","동료가 화면에 없을 때 화면 왼쪽에 표시합니다.",showRadio);
            Setting(2,"이름과 하는 일","가까이 있을 때 현재 작업을 함께 표시합니다.",showActivity);
            Setting(3,"공장 돕기","작업 중 전력이나 원료가 부족한 설비를 지원합니다.",support);
            Setting(4,"다른 행성 광석 가져오기","부족한 광석을 다른 행성에서 직접 캐 옵니다. 동료의 에너지를 사용합니다. 다이슨 스피어 목표에서는 이 설정이 꺼져 있어도 광석을 가져옵니다.",oreTrips);
            GUI.Label(new Rect(13,470,364,22),C("플레이어 상자 사용"),detail);
            for(int i=0;i<3;i++)
                if(Button(13+123*i,496,117,TakeLabels[i],i==takeIndex))
                {
                    int index=i;
                    pending=()=>ChangeTaking(index);
                }
            Setting(6,"개발자 정보 보기","작업 기록과 가방, 연료 정보를 표시합니다.",developer);
            if(developer.Value && Button(13,605,364,"개발자 정보")) pending=()=>Navigate(4);
            Card(651,76,"동료 이름");
            GUI.SetNextControlName("companion-name");
            nameEdit=GUI.TextField(new Rect(13,681,266,30),nameEdit,12);
            if(Button(286,681,91,"적용",true))
            {
                GUI.FocusControl(null);
                companionName.Value=CleanName(nameEdit);
                ReadName();
            }
            Card(727,80,"동료 위치 표시");
            if(EnemyGround.Active) GUI.Label(new Rect(13,811,374,28),C("다크 포그가 있는 세계는 아직 충분히 시험하지 않았습니다."),detail);
            for(int i=0;i<3;i++)
                if(Button(13+123*i,759,117,MarkLabels[i],(int)marker.Value==i))
                { marker.Value=(Marker)i; nextActivity=0; }
        }
        private void GoalPage()
        {
            if(confirming)
            {
                GUI.Label(new Rect(10,5,370,50),C("진행 중인 스피어 건설을 멈추고 새 목표를 시작하시겠습니까?"),detail);
                if(Button(0,66,190,"예",true)) pending=Issue;
                if(Button(200,66,190,"아니오")) pending=()=>Navigate(0);
                return;
            }
            for(int i=0;i<Tabs.Length;i++)
                if(Button(i*99,3,94,Tabs[i],tab==i))
                {
                    tab=i; search=message=""; choice=null; GUI.FocusControl(null); refreshList=true;
                }
            if(tab==0)
                GUI.Label(new Rect(10,48,370,78),C("연구와 생산을 진행합니다. 다른 행성에도 광산과 물류 기지를 건설해 다이슨 스피어 한 겹을 완성합니다."),detail);
            else DrawTargets();
            float y=tab==0 ? 136 : tab==1 ? 389 : 349;
            GUI.enabled=!refreshList && !npc.Following &&
                (tab==0 ? npc.Body!=null && !npc.Offscreen : choice!=null);
            if(Button(0,y,390,"이 목표로 정하기",true)) { GUI.FocusControl(null); pending=Issue; }
            GUI.enabled=true;
            string hold=tab==0 ? null : npc.WishHold;
            string away=npc.AwayNote(false);
            bool request=hold==null && npc.CanWish((CompanionGoal)tab,mode==0);
            GUI.Label(new Rect(10,y+33,370,48),C(hold!=null ? hold :
                away!=null && npc.Following ? away+" · 착륙 후 목표 설정 가능" :
                away!=null && request ? away+" · 복귀 후 요청 진행" : request ?
                "스피어 건설과 함께 진행합니다." : tab!=0 && npc.SphereOrder ? "목표 완료 후 스피어 건설을 재개합니다." :
                npc.Offscreen ? "다른 행성으로 이동할 때 시간과 에너지가 필요합니다." : "미완성 설비부터 확인합니다."),muted);
        }
        private void DrawTargets()
        {
            GUI.Label(new Rect(5,46,44,26),C("검색"),detail);
            GUI.SetNextControlName("companion-search");
            string query=GUI.TextField(new Rect(48,45,236,29),search,48);
            if(query!=search) { search=query; dirty=true; }
            if(Button(291,44,99,"새로 고침")) refreshList=true;
            listScroll=GUI.BeginScrollView(new Rect(0,82,390,144),listScroll,new Rect(0,0,364,Math.Max(144,filtered.Length*31)));
            try
            {
                if(filtered.Length==0) GUI.Label(new Rect(10,0,340,32),C("선택 가능한 목표 없음"),detail);
                int first=Math.Max(0,(int)(listScroll.y/31));
                for(int i=first;i<filtered.Length && i<first+6;i++)
                {
                    var entry=filtered[i];
                    if(GUI.Button(new Rect(0,i*31,364,29),entry.Caption,choice==entry ? selected : skin.button)) choice=entry;
                }
            }
            finally { GUI.EndScrollView(); }
            if(choice!=null) GUI.Label(new Rect(6,230,376,31),choice.Caption,accent);
            if(tab==1)
            {
                for(int i=0;i<Modes.Length;i++) if(Button(i*131,266,126,Modes[i],mode==i)) mode=i;
                GUI.Label(new Rect(5,303,152,32),C("분당 생산 목표"),detail);
                GUI.SetNextControlName("companion-rate");
                rate=GUI.TextField(new Rect(160,304,108,28),rate,10);
                GUI.Label(new Rect(276,303,98,32),C("개 / 분"),detail);
                GUI.Label(new Rect(5,338,380,44),C("현재 행성에 건설합니다. 행성을 떠나면 복귀 후 건설을 재개합니다."),muted);
            }
            else if(tab==2) GUI.Label(new Rect(5,266,380,56),C("선행 기술부터 연구합니다."),detail);
            else
            {
                GUI.Label(new Rect(5,266,152,32),C("동료가 모을 수량"),detail);
                GUI.SetNextControlName("companion-amount");
                amount=GUI.TextField(new Rect(160,267,108,28),amount,6);
            }
        }

        // UpdateGameStates refreshes inputing from Unity's InputField after
        // OnUpdate. Keep IMGUI focus visible to the build bar as well.
        [HarmonyPatch(typeof(VFInput),"UpdateGameStates")]
        private static class TypingGuard
        {
            private static void Postfix()
            {
                try { InputGuard.Capture(); InputGuard.RefreshMouse(); }
                catch(Exception ex) { CompanionVoice.Fail(ex); }
            }
        }

        [HarmonyPatch(typeof(VFInput),"OnUpdate")]
        private static class InputGuard
        {
            private static bool forced;
            internal static void Release()
            {
                if(forced) VFInput.inputing=false;
                forced=false;
            }
            internal static void Capture()
            {
                forced=false;
                if(!VFInput.inputing && PanelVisible() && instance.editing)
                    forced=VFInput.inputing=true;
            }
            private static bool PanelVisible()
            {
                return instance!=null && instance.open && !VFInput.inFullscreenGUI && !CompanionVoice.Paused &&
                    GameMain.isRunning && !DSPGame.IsMenuDemo && InterfaceVisible();
            }
            // The first button owns the drag through its release frame. A positive
            // mask belongs to the panel, a negative mask stays with the game.
            private static int DragOwner(int previous,int down,int active,bool over)
            {
                if(active==0) return 0;
                bool panel=(Math.Abs(previous)&active&~down)!=0 ? previous>0 : down!=0 && over;
                return panel ? active : -active;
            }
            private static int FrameOwner(int previous,int down,int held,int released,bool over)
            {
                // A fresh press inherits only buttons still held, never a simultaneous release.
                return DragOwner(previous,down,held|down|(down==0 ? released : 0),over);
            }
            private static bool PanelPointer()
            {
                var p=instance;
                if(!PanelVisible())
                {
                    if(p!=null) p.panelDrag=0;
                    return false;
                }
                bool over=p.panel.Contains(Mouse());
                if(p.panelFrame!=Time.frameCount)
                {
                    int down=0,held=0,released=0;
                    for(int b=0;b<3;b++)
                    {
                        if(Input.GetMouseButtonDown(b)) down|=1<<b;
                        if(Input.GetMouseButtonUp(b)) released|=1<<b;
                        else if(Input.GetMouseButton(b)) held|=1<<b;
                    }
                    p.panelDrag=FrameOwner(p.panelDrag,down,held,released,over);
                    p.panelFrame=Time.frameCount;
                }
                return p.panelDrag==0 ? over : p.panelDrag>0;
            }
            private static void Prefix(out bool __state)
            {
                __state=false;
                try
                {
                    Release();
                    Capture();
                    __state=forced;
                    // OnUpdate reads the wheel before refreshing inScrollView from Unity.
                    if(PanelPointer()) VFInput.inScrollView=true;
                    if(instance!=null && Input.GetKeyDown(KeyCode.F7) && BuildKeyBusy())
                        instance.buildKeyFrame=Time.frameCount;
                }
                catch(Exception ex) { CompanionVoice.Fail(ex); }
            }
            private static void Postfix(bool __state)
            {
                if(__state && instance==null) Release();
                try { Guard(); }
                catch(Exception ex) { CompanionVoice.Fail(ex); }
            }
            internal static void RefreshMouse()
            {
                var plugin=instance;
                // FixedUpdate and GameLogic recompute onGUI after OnUpdate, before the build tools.
                if(PanelPointer())
                {
                    VFInput.onGUI=VFInput.onGUIOperate=true;
                    VFInput.UseMouseLeft();
                    VFInput.UseMouseRight();
                    return;
                }
                if(plugin!=null && plugin.consumedFrame==Time.frameCount && !VFInput.inFullscreenGUI)
                {
                    VFInput.onGUI=VFInput.onGUIOperate=true;
                    VFInput.UseMouseLeft();
                }
            }
            private static void Guard()
            {
                var plugin = instance;
                if (plugin == null || CompanionVoice.Paused || VFInput.inFullscreenGUI || !GameMain.isRunning || !InterfaceVisible()) return;
                if(plugin.heldClick || plugin.consumedFrame==Time.frameCount || plugin.Hit(Mouse())>=0 || !VFInput.onGUI && plugin.Pointing())
                {
                    plugin.consumedFrame=Time.frameCount;
                    plugin.heldClick=Input.GetMouseButton(0);
                    VFInput.onGUI=VFInput.onGUIOperate=true;
                    VFInput.UseMouseLeft();
                }
                if(!plugin.open) return;
                if (PanelPointer())
                {
                    VFInput.onGUI = VFInput.onGUIOperate = true;
                    VFInput.UseMouseLeft();
                    VFInput.UseMouseRight();
                }
                if (Input.GetKeyDown(KeyCode.Escape)) { VFInput.UseEscape(); plugin.useGUILayout=plugin.open=plugin.editing=false; ReleaseKeys(); Release(); }
            }
        }
    }
}
