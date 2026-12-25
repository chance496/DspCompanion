using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The panel keeps the full plan. A pickup needs its purpose as well as
    // its item, especially when the forge is working on a different part.
    internal static class CompanionActivity
    {
        internal static string Current(Companion npc)
        {
            if (npc.Finished) return "목표 완료";
            if (!npc.Running) return "일시 정지";
            if (!string.IsNullOrEmpty(npc.RevampStatus)) return Summarize(npc.RevampStatus,null);
            if (npc.Waiting && npc.WaitingItem > 0)
                return WithGoal(npc.Status, LayoutPlanner.ItemName(npc.WaitingItem), " 공급 대기");
            string making = null;
            var mecha = npc.Body.mecha;
            var tasks = mecha != null && mecha.forge != null ? mecha.forge.tasks : null;
            if (tasks != null && tasks.Count > 0 && tasks[0] != null)
            {
                var recipe = LDB.recipes.Select(tasks[0].recipeId);
                if (recipe != null && recipe.Results != null && recipe.Results.Length > 0)
                    making = LayoutPlanner.ItemName(recipe.Results[0]);
            }
            return Summarize(npc.Status, making);
        }

        private static string Short(string name, string action)
        {
            name = name.Trim();
            int split = name.LastIndexOf(" · ", StringComparison.Ordinal);
            if (split >= 0) name = name.Substring(split + 3).Trim();
            if (name.Length == 0) return action.Trim();
            int limit = 19 - action.Length;
            if (name.Length > limit) name = name.Substring(0, limit - 1).Trim() + "…";
            return name + action;
        }

        private static string WithGoal(string status, string item, string action)
        {
            string plan = status ?? "";
            string goal = "";
            if (plan.Contains("전력망 증설") || plan.Contains("전력 설비") || plan.Contains("전력 증설") ||
                plan.Contains("풍력 발전") || plan.Contains("풍력발전") || plan.Contains("风力涡轮机"))
                goal = "전력 증설";
            else if (plan.Contains("그린") || plan.Contains("중력 매트릭스") || plan.Contains("녹색 매트릭스") ||
                plan.Contains("引力矩阵") || plan.Contains("Gravity Matrix")) goal = "그린 준비";
            else if (plan.Contains("로켓") || plan.Contains("발사대") || plan.Contains("사일로")) goal = "발사 준비";
            else if (plan.Contains("궤도 수집") || plan.Contains("가스 수집")) goal = "가스 수집";
            else if (plan.Contains("보라") || plan.Contains("정보 매트릭스") || plan.Contains("信息矩阵")) goal = "퍼플 준비";
            else if (plan.Contains("노란") || plan.Contains("구조 매트릭스") || plan.Contains("结构矩阵")) goal = "옐로 준비";
            else if (plan.Contains("연구")) goal = "연구 준비";
            else if (plan.Contains("공장 증설")) goal = "공장 증설";

            if (item=="磁线圈" || item=="자기 코일" || item=="자기장 코일" || item=="Magnetic Coil" ||
                item=="Magnetic coil") item="코일";
            if (item=="处理器" || item=="Processor") item="프로세서";
            string prefix = goal.Length==0 ? "" : goal + " · ";
            int room = 24 - prefix.Length - action.Length;
            if (item.Length>room) item=item.Substring(0,room-1).TrimEnd(new[]{' '})+"…";
            return prefix + item + action;
        }

        // The last line is the active pickup. Earlier lines may include
        // both a longer-term goal and an unrelated craft in progress.
        private static string PickupItem(string line)
        {
            int end=line.IndexOf(" 수거",StringComparison.Ordinal);
            if (end<=0 || line.Contains("수거 공간이") || line.Contains("수거처")) return null;
            string item=line.Substring(0,end);
            foreach (string prefix in new[]{"생산 벨트에서 ","가동 중인 채굴기에서 ","채굴기에서 ",
                "생산 설비에서 ","제작과 병행해 ","연구 보충용 "})
                if (item.StartsWith(prefix,StringComparison.Ordinal)) { item=item.Substring(prefix.Length); break; }
            foreach (string suffix in new[]{" 생산 설비의 "," 건설용 보관함"," 연구 중간재"," 채굴기 잉여분",
                " 잉여분"," 재고"," 일괄"})
            {
                int cut=item.IndexOf(suffix,StringComparison.Ordinal);
                if (cut>0) item=item.Substring(0,cut);
            }
            int count=item.LastIndexOf(' ');
            if (count>0 && count+1<item.Length && char.IsDigit(item[count+1]) && item.EndsWith("개",StringComparison.Ordinal))
                item=item.Substring(0,count);
            if (item.Length==0 || item=="자재" || item=="생산품" || item=="재고" || item.Contains("부족") ||
                item.Contains(" · ") || item.Contains("경로")) return null;
            return item;
        }

        internal static bool RowReason(string line)
        {
            return line.StartsWith("재료 부족",StringComparison.Ordinal) || line.Contains(" 가득 참 · ") ||
                line.StartsWith("자리 부족",StringComparison.Ordinal) || line.StartsWith("전력 부족",StringComparison.Ordinal) ||
                line.StartsWith("연구 해금 대기",StringComparison.Ordinal) || line.StartsWith("공급 대기 · ",StringComparison.Ordinal) ||
                line.StartsWith("연구 진행 중",StringComparison.Ordinal) || line.StartsWith("건설 주문 대기",StringComparison.Ordinal) ||
                line.Contains(" 광석 부족 · ") || line.StartsWith("수소 부족 · ",StringComparison.Ordinal) ||
                line.StartsWith("공급처 확인 중",StringComparison.Ordinal);
        }
        internal static string Summarize(string status, string making)
        {
            string line = (status ?? "").Trim();
            int revamp=line.IndexOf(" 공장 리뱀핑",StringComparison.Ordinal);
            if(revamp>0)
            {
                var name=line.Substring(0,revamp);
                int newline=name.LastIndexOf('\n');
                if(newline>=0) name=name.Substring(newline+1);
                return Short(name,line.Contains("리뱀핑 완료") ? " 공장 개선 완료" : " 공장 리뱀핑 중");
            }
            int at = line.LastIndexOf('\n');
            if (at >= 0) line = line.Substring(at + 1).Trim();
            if(RowReason(line)) return line;
            string step;
            if(CompanionLines.RowWork(ref line,out step) && line.Length==0 && string.IsNullOrEmpty(making)) return step;
            if (line.Contains("착륙 중")) return "작업지 착륙 중";
            if (line.Contains("비행 중")) return "작업지로 비행 중";
            if (line.Contains("우회") || line.Contains("벗어나는 중")) return "우회로 찾는 중";
            if (line.Contains("연료칸") || line.Contains("연료 일괄") || line.Contains("일괄 장전")) return "연료 보충 중";
            if (line.Contains("연료 보관함 입고")) return "연료 입고 대기";
            if (line.Contains("수거"))
            {
                // Without a purpose there is room to say that this is the walk.
                string item=PickupItem(line);
                string goal=item==null ? null : WithGoal(status,item," 수거");
                if (goal!=null && (goal.Contains(" · ") || !line.Contains(" 수거 · 보관함"))) return goal;
            }
            at = line.LastIndexOf(" 보관함 입고 대기", StringComparison.Ordinal);
            if (at >= 0) return Short(line.Substring(0,at), " 입고 대기");
            at = line.LastIndexOf(" 수거 · 보관함", StringComparison.Ordinal);
            if (at >= 0) return Short(line.Substring(0,at), " 수거하러 이동 중");
            at = line.LastIndexOf(" 공급 증설", StringComparison.Ordinal);
            if (at >= 0) return Short(line.Substring(0,at), " 공급 증설 중");
            if (line.Contains("첫 입고 확인") || line.Contains("입고 확인 중")) return "공장 가동 확인 중";
            if (line.Contains("채집 중")) return line.Contains("연료") ? "연료 채집 중" : "자원 채집 중";
            const string mining = "채굴 중 ";
            at = line.LastIndexOf(mining, StringComparison.Ordinal);
            if (at >= 0) return Short(line.Substring(at + mining.Length), " 채굴 중");
            if (line.Contains("운반 중")) return line.Contains("큐브") || line.Contains("매트릭스") ? "큐브 운반 중" : "자재 운반 중";
            if (line.Contains("이동 중") || line.Contains("위치로 이동"))
                return line.Contains("수거") || line.Contains("보관함") ? "자재 수거하러 이동 중" :
                    line.Contains("부지") || line.Contains("건설") || line.Contains("설치") ? "건설 현장으로 이동 중" : "작업지로 이동 중";
            if (line.Contains("초 뒤 부지") || line.Contains("초 후 부지")) return "부지 재확인 대기";
            if (line.Contains("건설 위치가 막혀")) return "건설 위치 확인 중";
            if (line.Contains("전력 타워 위치 조정")) return "전력 타워 위치 조정 중";
            at = line.LastIndexOf(" 생산 부지", StringComparison.Ordinal);
            if (at >= 0) return Short(line.Substring(0, at), " 부지 확인 중");
            if (line.Contains("부지") || line.Contains("예정지") || line.Contains("빈 지면"))
                return line.Contains("채굴기") ? "채굴기 부지 확인 중" : "부지 확인 중";
            if (line.Contains("건설 중")) return "설비 건설 중";
            if (!string.IsNullOrEmpty(making)) return Short(making, " 제작 중");
            const string craft = "기체 제작 중 ";
            at = line.LastIndexOf(craft, StringComparison.Ordinal);
            if (at >= 0)
            {
                string item = line.Substring(at + craft.Length);
                int count = item.IndexOf('×');
                return Short(count < 0 ? item : item.Substring(0, count), " 제작 중");
            }
            if (line.Contains("재고 수거") || line.Contains("수거 중") || line.Contains("일괄 수거")) return "자재 수거 중";
            if (line.Contains("재고") || line.Contains("건설 자재")) return "자재 확인 중";
            if (line.Contains("전력") || line.Contains("발전") || line.Contains("송전")) return "전력망 확인 중";
            if (line.Contains("연결 중")) return "공급 라인 연결 중";
            if (line.Contains("연결") || line.Contains("경로")) return "공급 경로 확인 중";
            if (line.Contains("큐브") || line.Contains("매트릭스")) return "연구 큐브 보급 중";
            if (line.Contains("연구") || status != null && status.Contains("기술 연구")) return "기술 연구 중";
            if (line.Contains("입고 대기") || line.Contains("공급 대기")) return "자재 입고 대기";
            if (line.Contains("생산") || line.Contains("공급")) return "생산 라인 확인 중";
            if (line.Contains("건설")) return "건설 준비 중";
            if (line.Length > 0 && line.Length <= 19 && line.EndsWith("중", StringComparison.Ordinal)) return line;
            return step ?? "다음 작업 확인 중";
        }

        private static string ItemKind(string value,string kind,out string item)
        {
            int split=value.LastIndexOf(" · ",StringComparison.Ordinal);
            item=(split<0 ? value : value.Substring(split+3)).Trim();
            return kind;
        }

        internal static string ItemName(int id)
        {
            var proto=id>0 && LDB.items!=null ? LDB.items.Select(id) : null;
            return proto==null ? null : proto.name;
        }

        internal static string Making(Player body)
        {
            var m=body==null ? null : body.mecha;
            var tasks=m==null || m.forge==null ? null : m.forge.tasks;
            if(tasks==null || tasks.Count==0 || tasks[0]==null || LDB.recipes==null) return null;
            var r=LDB.recipes.Select(tasks[0].recipeId);
            return r==null || r.Results==null || r.Results.Length==0 ? null : ItemName(r.Results[0]);
        }

        internal static string Describe(Companion npc,out string item)
        {
            item=null;
            if(npc==null) return "idle";
            if(npc.Finished) return "done";
            if(!npc.Running) return "pause";
            string status=npc.RevampStatus, making=null;
            if(string.IsNullOrEmpty(status))
            {
                if(npc.Waiting && npc.WaitingItem>0)
                {
                    item=ItemName(npc.WaitingItem);
                    return "waititem";
                }
                status=npc.Status;
                making=Making(npc.Body);
                if(string.IsNullOrEmpty(status) && string.IsNullOrEmpty(making)) return "idle";
            }
            string line = (status ?? "").Trim();
            int revamp=line.IndexOf(" 공장 리뱀핑",StringComparison.Ordinal);
            if(revamp>0)
            {
                var name=line.Substring(0,revamp);
                int newline=name.LastIndexOf('\n');
                if(newline>=0) name=name.Substring(newline+1);
                return ItemKind(name,line.Contains("리뱀핑 완료") ? "remodeldone" : "remodel",out item);
            }
            int at = line.LastIndexOf('\n');
            if (at >= 0) line = line.Substring(at + 1).Trim();
            if (line.Contains("착륙 중")) return "landing";
            if (line.Contains("비행 중")) return "flying";
            if (line.Contains("우회") || line.Contains("벗어나는 중")) return "detour";
            if (line.Contains("연료칸") || line.Contains("연료 일괄") || line.Contains("일괄 장전")) return "refuel";
            if (line.Contains("연료 보관함 입고")) return "fuelwait";
            if (line.Contains("수거"))
            {
                // Without a purpose there is room to say that this is the walk.
                string pickup=PickupItem(line);
                string goal=pickup==null ? null : WithGoal(status,pickup," 수거");
                if (goal!=null && (goal.Contains(" · ") || !line.Contains(" 수거 · 보관함"))) return ItemKind(pickup,"pickup",out item);
            }
            at = line.LastIndexOf(" 보관함 입고 대기", StringComparison.Ordinal);
            if (at >= 0) return ItemKind(line.Substring(0,at),"waitbox",out item);
            at = line.LastIndexOf(" 수거 · 보관함", StringComparison.Ordinal);
            if (at >= 0) return ItemKind(line.Substring(0,at),"pickupwalk",out item);
            at = line.LastIndexOf(" 공급 증설", StringComparison.Ordinal);
            if (at >= 0) return ItemKind(line.Substring(0,at),"expand",out item);
            if (line.Contains("첫 입고 확인") || line.Contains("입고 확인 중")) return "checkrun";
            if (line.Contains("채집 중")) return line.Contains("연료") ? "gatherfuel" : "gather";
            const string mining = "채굴 중 ";
            at = line.LastIndexOf(mining, StringComparison.Ordinal);
            if (at >= 0) return ItemKind(line.Substring(at+mining.Length),"mine",out item);
            if (line.Contains("운반 중")) return line.Contains("큐브") || line.Contains("매트릭스") ? "carrycube" : "carry";
            if (line.Contains("이동 중") || line.Contains("위치로 이동"))
                return line.Contains("수거") || line.Contains("보관함") ? "walkpickup" :
                    line.Contains("부지") || line.Contains("건설") || line.Contains("설치") ? "walksite" : "walk";
            if (line.Contains("초 뒤 부지") || line.Contains("초 후 부지")) return "sitewait";
            if (line.Contains("건설 위치가 막혀")) return "siteblocked";
            if (line.Contains("전력 타워 위치 조정")) return "polemove";
            at = line.LastIndexOf(" 생산 부지", StringComparison.Ordinal);
            if (at >= 0) return ItemKind(line.Substring(0,at),"sitecheck",out item);
            if (line.Contains("부지") || line.Contains("예정지") || line.Contains("빈 지면"))
                return line.Contains("채굴기") ? "siteminer" : "site";
            if (line.Contains("건설 중")) return "build";
            if (!string.IsNullOrEmpty(making)) return ItemKind(making,"craft",out item);
            const string craft = "기체 제작 중 ";
            at = line.LastIndexOf(craft, StringComparison.Ordinal);
            if (at >= 0)
            {
                string product = line.Substring(at + craft.Length);
                int count = product.IndexOf('×');
                return ItemKind(count<0 ? product : product.Substring(0,count),"craft",out item);
            }
            if (line.Contains("재고 수거") || line.Contains("수거 중") || line.Contains("일괄 수거")) return "pickup";
            if (line.Contains("재고") || line.Contains("건설 자재")) return "stock";
            if (line.Contains("전력") || line.Contains("발전") || line.Contains("송전")) return "power";
            if (line.Contains("연결 중")) return "connect";
            if (line.Contains("연결") || line.Contains("경로")) return "route";
            if (line.Contains("큐브") || line.Contains("매트릭스")) return "cube";
            if (line.Contains("연구") || status != null && status.Contains("기술 연구")) return "research";
            if (line.Contains("입고 대기") || line.Contains("공급 대기")) return "inbound";
            if (line.Contains("생산") || line.Contains("공급")) return "line";
            if (line.Contains("건설")) return "prepare";
            if (line.Length > 0 && line.Length <= 19 && line.EndsWith("중", StringComparison.Ordinal)) return "next";
            return "next";
        }

        internal static bool TryLayout(Vector3 screen, float horizon, int width, int height, float labelWidth, out Rect area)
        {
            area = new Rect();
            if (!(screen.z > 0 && horizon > -0.5f && screen.x >= 0 && screen.x <= width &&
                screen.y >= 0 && screen.y <= height && labelWidth > 0 && labelWidth <= width - 8)) return false;
            float left = Math.Max(4f, Math.Min(width - labelWidth - 4f, screen.x - labelWidth * 0.5f));
            float top = height - screen.y - 32f;
            if (top < 2f) return false;
            if(left<256 && top<335) left=256;
            if(left+labelWidth>width-4 || top+25>height) return false;
            area = new Rect((float)Math.Round(left), (float)Math.Round(top), labelWidth, 25f);
            return true;
        }
    }

    internal static class CompanionNews
    {
        internal struct Entry { internal string Cue,What; internal int Item,Count,Place; internal long Tick; }
        internal static volatile bool Listening;
        private static readonly Entry[] news=new Entry[64];
        private static int read,size;
        internal static long Tick;
        // A separate four-entry history survives the speech consumer draining
        // the queue, including when chatter is disabled. No game calls in Tell.
        private static readonly Entry[] shared=new Entry[4];
        private static readonly long[] times=new long[4];
        private static void Remember(Entry e)
        {
            if(!e.Cue.StartsWith("coop.",StringComparison.Ordinal) && !e.Cue.StartsWith("repair.",StringComparison.Ordinal)
                && e.Cue!="take.player" && e.Cue!="put.box" && e.Cue!="hand.over" && e.Cue!="skip.row") return;
            long now=DateTime.UtcNow.Ticks;
            int slot=0;
            if(e.Cue=="take.player" || e.Cue=="coop.use")
                for(int i=0;i<shared.Length;i++)
                {
                    var prior=shared[i];
                    if(prior.Item!=e.Item || prior.Count!=e.Count || now-times[i]>3*TimeSpan.TicksPerSecond) continue;
                    if(e.Cue=="coop.use" && prior.Cue=="take.player") return;
                    if(e.Cue=="take.player" && prior.Cue=="coop.use")
                    {
                        for(int j=i;j<3;j++) { shared[j]=shared[j+1]; times[j]=times[j+1]; }
                        shared[3]=default(Entry); times[3]=0;
                        break;
                    }
                }
            while(slot<3 && shared[slot].Cue!=null && (shared[slot].Cue!=e.Cue || shared[slot].Item!=e.Item)) slot++;
            for(int i=slot;i>0;i--) { shared[i]=shared[i-1]; times[i]=times[i-1]; }
            shared[0]=e; times[0]=now;
        }
        internal static List<string> Together()
        {
            var result=new List<string>(4);
            Entry[] rows;
            long earliest=DateTime.UtcNow.AddMinutes(-10).Ticks;
            lock(news)
            {
                rows=new Entry[4];
                for(int i=0;i<4;i++) if(times[i]>=earliest) rows[i]=shared[i];
            }
            foreach(var e in rows)
            {
                if(e.Cue==null) continue;
                string item=(e.Cue.StartsWith("repair.",StringComparison.Ordinal) && e.Place>0 ?
                    CompanionActivity.ItemName(e.Place) : null) ?? CompanionActivity.ItemName(e.Item) ?? "자재";
                string amount=e.Count>0 ? " "+e.Count.ToString("N0")+"개" : "";
                switch(e.Cue)
                {
                    case "coop.release": result.Add(item+" 벨트 끝 사용 종료"); break;
                    case "repair.wait": result.Add("플레이어 건설 중 · 수리 연기"); break;
                    case "coop.tail": result.Add(item+" 벨트 끝을 물류탑에 연결"); break;
                    case "coop.use": result.Add("플레이어 공장에서 "+item+amount+" 사용"); break;
                    case "skip.row": case "coop.skip": result.Add(item+" 공급 충분 · 건설 생략"); break;
                    case "coop.extend": result.Add(item+" 생산 라인 확장"); break;
                    case "coop.fixed": result.Add(item+" 생산 라인 수리"); break;
                    case "coop.power": result.Add("전력망 공동 사용"); break;
                    case "coop.link": result.Add("끊긴 전력망 연결"); break;
                    case "coop.jam": result.Add(item+" 가득 참 · 추가 건설 보류"); break;
                    case "repair.left": result.Add(item+amount+" 철거 못 함 · 그대로 둠"); break;
                    case "coop.station": result.Add("물류 기지에서 "+item+" 공동 사용"); break;
                    case "take.player": result.Add("플레이어 상자에서 "+item+amount+" 사용"); break;
                    case "put.box": result.Add("상자에 "+item+amount+" 보관"); break;
                    case "hand.over": result.Add("플레이어에게 "+item+amount+" 전달"); break;
                    case "repair.refused": result.Add(item+" 위치 장애물로 복구 보류"); break;
                    case "repair.start": result.Add(item+" 수리 시작"); break;
                    case "repair.done": result.Add(item+" 수리 완료"); break;
                    case "repair.given": result.Add("플레이어가 놓은 "+item+" 사용"); break;
                    case "repair.setup": result.Add(item+" 설정 완료"); break;
                    case "repair.yield": result.Add(item+" 위치 확보"); break;
                }
            }
            return result;
        }
        internal static void Tell(string cue,int item=0,int count=0,int place=0)
        {
            Report(cue,item,count,place,null);
        }
        internal static void Report(string cue,int item,int count,int place,string what)
        {
            if(!Listening) return;
            try
            {
                lock(news)
                {
                    if(!Listening || string.IsNullOrEmpty(cue)) return;
                    news[(read+size)%64]=new Entry { Cue=cue,Item=item,Count=count,Place=place,What=what,
                        Tick=System.Threading.Interlocked.Read(ref Tick) };
                    Remember(news[(read+size)%64]);
                    if(size<64) size++;
                    else read=(read+1)%64;
                }
            }
            catch(Exception ex) { CompanionVoice.Fail(ex); }
        }
        internal static bool Next(out Entry e)
        {
            lock(news)
            {
                e=default(Entry);
                if(size==0) return false;
                e=news[read]; news[read]=default(Entry);
                read=(read+1)%64; size--;
                return true;
            }
        }
        internal static void Clear()
        {
            lock(news)
            {
                Array.Clear(news,0,64);
                Array.Clear(shared,0,4); Array.Clear(times,0,4);
                read=size=0;
                System.Threading.Interlocked.Exchange(ref Tick,0);
            }
        }
    }

    internal static class CompanionLines
    {
        // <lines>
        private const string Pool=@"
#meet.first
왔어. 뭐부터 할까?
> 목표부터 [goal] = 여기서 맡길 일을 고를 수 있어.
> 일단 쉬어 [rest] = 그래. 잠깐 멈춰 있을게.
안녕. {me:이야}.
도착했어. 할 일은 동료 창에서 정해 주면 돼.
불러 줘서 왔어. 반갑다.
안녕. 둘이 하면 조금은 빨라지겠지.
여기구나. 할 일 많아 보이네.
나 왔어. 너는 하던 거 그대로 해.
안녕. 내가 지은 것도 편하게 써.
나야. 어디서부터 같이 할까?
> 내 옆부터 [come] = 우선 네 옆으로 갈게.
> 일 정할게 [goal] = 할 일은 여기서 고르면 돼.
#meet.load
다시 왔네. 뭐부터 볼래?
> 연구 [tech] = 연구 화면 열었어.
> 스피어 [sphere] = 스피어 화면 열었어.
> 네 가방 [trade] = 가져갈 거 있으면 여기서 꺼내.
지난번엔 여기까지 했구나.
저장한 데서 그대로 이어가면 돼.
왔구나. {me:이야}. 나도 방금 켜졌어.
다시 시작이네. 준비됐어.
안녕. 쉬다 온 거지?
> 좀 잤어 = 잘했네. 여긴 그동안 멈춰 있었어.
> 바빴어 = 고생했네. 여긴 그대로야.
또 보네. 여긴 저장한 그대로야.
기다리진 않았어. 시간이 멈춰 있었거든.
#meet.away
무전 들려? 나는 지금 {planet}에 있어.
> 잘 들려 = 멀어도 무전은 되네.
> 어디라고 [mark] = {planet:이야}. 내 자리를 표시했어.
왔네. 나 지금 다른 행성에 와 있어.
{me:은} 지금 {planet}에 있어.
여긴 {planet:이야}. 멀리 있어도 동료 창은 열려.
다른 행성인데도 무전은 되네.
나 {planet}에 있어. 만나려면 좀 걸리겠네.
#near.short
안녕. 이쪽은 별일 없지?
> 별일 없어 = 여기도 조용해.
> 전기 부족해 [power] = 발전기 놓을 곳부터 볼게.
> 좀 바빠 [quiet] = 그럼 말 좀 줄일게.
어, 또 보네.
여기서 마주쳤네. 반가워.
필요한 거 있어?
> 물건 좀 [trade] = 서로 가진 것부터 보자.
> 잠깐 와 줘 [come] = 가까이 갈게.
> 그냥 왔어 = 그럼 인사만 하지.
지나가는 길이야?
> 지나가다 봤어 = 그랬구나. 마주쳐서 반갑네.
> 데리러 왔어 [follow] = 그럼 뒤따라갈게.
왔구나. 천천히 둘러봐.
안녕, 나 여기 있어.
안녕. 바쁘지 않으면 잠깐 쉬었다 가.
그쪽 일은 좀 됐어?
> 거의 끝났어 = 그럼 곧 쉬겠네.
> 아직 멀었어 = 큰일이구나. 천천히 해.
가까우니까 말하기 편하다.
안녕. 나 {me:이야}.
왔네. 난 하던 일 하고 있었어.
내 가방도 여기서 열어 볼 수 있어.
> 좀 볼게 [trade] = 이게 지금 가진 거야.
> 그냥 갈게 = 그래. 길에서 또 보겠지.
여기서 둘이 자주 마주치겠네.
이 거리면 손짓도 보이겠다.
이 거리면 무전은 필요 없겠다.
가까이서 보니 반갑네.
안녕. 인사는 짧게 할게.
도와줄 일 있어?
> 같이 가자 [follow] = 뒤에서 따라갈게.
> 됐어 = 그래. 난 여기 있어.
#near.long
한참 안 보이더니. 어디 갔다 왔어?
> 광산에 = 원료 보러 갔구나.
> 다른 행성에 = 꽤 먼 길이었네.
> 바로 근처에 = 서로 비켜 갔나 봐.
왔구나. 이제 좀 덜 조용하겠다.
오랜만에 보네. 반갑다.
그쪽에서 재밌는 거 봤어?
> 큰 광맥 = 나중에 채굴기 놓기 좋겠네.
> 별거 없었어 = 평소랑 비슷했나 봐.
한참 만이네. 계속 무전으로만 얘기했지.
이제 가까이서 물건도 건넬 수 있겠네.
오랜만이네. 그동안 말 걸 상대가 없어서 조용했어.
한참 못 봤네. 잘 지냈어?
> 잘 지냈어 = 다행이네.
> 바빴어 = 그래 보였어. 좀 쉬어.
#near.busy
어, 왔네. 손이 좀 바빠.
> 건설도 도와줘 [build] = 이거 끝나면 네 건설 예정부터 볼게.
지금 {what} 때문에 바빠.
안녕. 일하던 중이라 인사만 할게.
왔네. {what} 때문에 왔다 갔다 하던 참이야.
손은 바빠도 내 가방은 열어 봐도 돼.
> 물건 좀 보자 [trade] = 지금 있는 건 이만큼이야.
> 일 계속해 [work] = 응. 하던 거 이어 갈게.
지금은 작업 중이야. 급한 거 있어?
> 잠깐 멈춰 [rest] = 일단 손 뗄게.
> 이리 와 [come] = 일 멈추고 네게 갈게.
> 아니 = 그럼 손에 든 일부터 마칠게.
일하다가 잠깐 고개만 들었어.
지금 바빠서 인사는 짧게 할게.
{what} 보러 온 거야?
> 보러 왔어 = 응. 천천히 구경해.
> 다른 일 있어 [goal] = 새 일은 여기서 정하면 돼.
이 근처에 볼일 있으면 편하게 봐.
#near.night
어두운데 잘 찾아왔어.
어두우니까 발밑 조심해.
밤에 보니까 반갑네. 조금.
밤에 여기서 다 만나네.
여긴 벌써 밤이네. 네가 온 쪽도 어두웠어?
> 밝았어 = 낮인 쪽에서 왔구나.
> 깜깜했어 = 밤길을 꽤 걸어왔네.
밤길에 동행이 생겼네.
어두워도 메카는 알아보겠네.
밤에 오면 낮이랑 느낌이 좀 다르지.
밤에 여기까지 무슨 일이야?
> 공사 중이야 = 밤에도 공장은 늘어나네.
> 쉬는 중이야 = 야경 보긴 괜찮은 시간이네.
밤이라 걸어오는 게 잘 안 보였어.
#near.again
오늘 자주 본다.
또 왔네. 뭐 찾아?
> 너 찾았어 [mark] = 다음엔 바로 찾게 내 위치를 화면에 표시해 둘게.
> 재료 [trade] = 내 가방에 있나 보자.
> 길 찾는 중 = 공장 안에선 길이 다 비슷해.
여기서 마주치는 게 버릇이 됐어.
우리 가는 길이 자꾸 겹치네.
이쯤이면 약속 장소로 써도 되겠다.
이번엔 좀 있다 갈 거야?
> 좀 있다 갈게 = 오늘은 길게 보겠네.
> 바로 갈 거야 = 이번에도 짧게 보는구나.
이 길이 지름길인가 봐.
여기서 또 마주칠 줄은 몰랐네.
또 만났어. 이 길은 둘 다 자주 쓰나 봐.
오늘 바쁘게 왔다 갔다 하네.
오늘은 인사만 여러 번 하네.
#near.stay
잠깐 같이 서 있자.
> 잠깐만 쉬자 [rest] = 응. 잠깐 멈출게.
> 따라와 [follow] = 그럼 같이 걷지.
옆에 있으니 물건 건네기 편하네.
이러고 있는 것도 나쁘진 않네.
한동안 여기 같이 있었네.
옆에 있으니까 시간이 금방 가네.
여기서 뭐 보고 있어?
> 공장 전체 = 여기선 공장이 한눈에 들어오지.
> 하늘 = 기계만 보는 것보단 낫지.
말없이 같이 있어도 돼.
여기서 기다리는 거 있어?
> 물건 나오는 거 = 첫 물건은 좀 오래 걸리더라.
> 그냥 서 있어 = 그럼 딱히 급한 건 없겠네.
여기서 한참 봤더니 땅 모양이 눈에 익었어.
내 짐도 좀 볼래?
> 뭐 들었어 [trade] = 지금 꺼낼 수 있는 건 여기 있어.
> 내 짐부터 봐 [trade] = 네 가방에서 이쪽으로 옮겨도 돼.
> 다음에 = 응. 보고 싶을 때 말해.
이제 움직일 거야?
> 뒤따라와 [follow] = 응. 뒤에서 따라갈게.
> 여기서 좀 쉬어 [rest] = 그럼 여기서 멈춰 있을게.
> 다시 일해 [work] = 작업으로 돌아갈게.
가까이 온 김에 일 하나 정할까?
> 목표부터 보자 [goal] = 여기서 하나 고를 수 있어.
> 옆에 있어 줘 [come] = 잠깐 네 옆에 있을게.
가만히 있어도 그림자는 조금씩 움직이네.
#walk.together
같이 가는 거야?
> 따라와 [follow] = 네가 가는 대로 걸을게.
> 길만 같아 = 갈 데가 비슷한가 보네.
발 맞출 필요는 없어.
여기 볼일 있어?
> 지으러 왔어 = 땅 보러 왔구나.
> 구경 중이야 = 걷다 보면 안 보이던 게 보이더라.
조용히 걷는 것도 괜찮네.
걷다 보면 공장 지을 자리가 눈에 들어와.
벨트 깔아 두면 짐은 안 들고 걸어도 될 텐데.
나란히 걸으니까 좀 낫네.
오늘은 가는 길이 같네.
둘이 걸으니까 덜 심심하네.
#player.jump
방금 뛴 거, 인사야?
> 인사 맞아 = 그럼 나도 인사. 안녕.
> 그냥 뛰었어 = 응. 그럴 때도 있지.
방금 뛰는 거 봤어.
뛰는 거 잘 보여.
안 뛰어도 거기 있는 거 알아.
몇 번 뛰니까 멀리서도 보이겠다.
꽤 높이 뛰네.
#player.flyby
방금 지나간 거 너지?
> 나 맞아 = 잠깐 그림자가 지나가더라.
> 나 아니야 = 그럼 드론이었나 보네.
날아다니니까 편해 보이네.
하늘길은 안 막혀서 좋겠다.
머리 위로 뭐가 지나가길래 봤더니 너였네.
빠르네. 금방 지나갔어.
머리 위로 지나가네. 바쁜가 보다.
#player.far
다녀와. 멀어도 무전은 돼.
멀리 가네. 지도 보면서 다녀.
멀리 가네. 내 위치는 표시할 수 있어.
> 표시해 줘 [mark] = 내가 있는 곳에 표시했어.
> 괜찮아 = 그래. 필요하면 말해.
멀리 가는구나. 조심해.
멀리 가네. 여긴 내가 하고 있을게.
#player.idle
한동안 가만히 있네. 천천히 해.
잠깐 멈춰 있네. 쉬는 건 좋은 거야.
자리 비운 거면 천천히 와.
한참 조용하네.
잠깐 숨 돌리는 중이야?
> 좀 쉬려고 = 그래. 천천히 쉬어.
> 생각 중이야 = 그래서 한동안 가만있었구나.
#player.back
왔구나. 잠깐 조용했어.
아까부터 조용하더라. 뭐 보고 있었어?
> 연구 봤어 = 다음에 열릴 게 궁금하지.
> 공장 봤어 = 서서 보기엔 꽤 넓지.
> 딴 데 봤어 = 기계 말고도 볼 건 있지.
다시 움직이는구나.
쉬었으면 다시 해 볼까.
다시 움직이네. 하던 거 이어서 하면 돼.
#take.player
네 공장에서 {item:을} 좀 가져왔어.
네 공장에서 챙긴 {item:은} {n}개야.
네 공장에서 {item} 좀 덜어 왔어. {n}개야.
{item:이} 필요해서 네 공장에서 {n}개만 가져왔어.
네 {item} 좀 나눠 쓸게. {n}개 가져왔어.
네 공장에 {item:이} 딱 있네. {n}개 가져왔어.
네 {item} {n}개 없어진 거, 내가 가져온 거야.
네 쪽에서 {item} 챙겼어. 고마워.
네 공장에서 {item} 좀 꺼내 썼어. 나눠 쓰니 편하네.
네 공장에서 {item} {n}개 가져왔어. 고마워.
네 공장에 있던 {item:을} 내 가방에 넣었어.
네 {item} 수가 줄었으면 내가 가져가서야.
#take.player.big
네 {item} {n}개 가져왔어. 좀 많지.
{item:이} 많이 필요해서 네 공장에서 {n}개 챙겼어.
네 공장에서 {item} {n}개 가져왔어. 꽤 무겁네.
네 {item} {n}개 빠졌을 거야. 내가 챙겼어.
이번에 네 공장에서 챙긴 {item:은} {n}개야. 좀 많아.
네 {item} {n}개 챙겼어. 이만큼이면 꽤 든든하네.
네 공장에서 {item} {n}개 가져다 쓸게. 고마워.
네 {item} 많이 챙겼어. {n}개면 내 가방도 제법 차네.
#take.again
네 공장에서 또 {item} 가져왔어. 쓰는 데가 많네.
네 {item} 또 {n}개 가져갈게. 이쯤이면 단골이야.
{item} 가지러 네 공장에 또 들렀어.
네 {item} 또 가져왔어. 생산을 좀 늘려야 할지도 모르겠다.
아까 {item} 가져갔는데 또 필요하더라. 네 공장에서 더 챙겼어.
{item} 쓸 일이 자주 생기네. 네 공장에서 또 가져왔어.
네 {item} 또 {n}개 챙겼어. 고마워.
네 공장에 {item} 가지러 다니는 것도 일이네.
네 공장에 {item:이} 또 있길래 챙겼어. 볼 때마다 반갑네.
#put.box
{item} {n}개 넣어 뒀어.
상자에 {item} {n}개 채워 놨어.
{item:은} 상자에 뒀어.
상자에 {item} {n}개 있어. 네가 써도 돼.
상자에 {item} 넣어 뒀어. 필요하면 써.
내 가방 대신 상자에 {item} 넣었어.
{item} 찾을 땐 상자부터 보면 돼.
상자 열어 보면 {item} 있을 거야.
{item} 가지러 나한테 올 필요 없어. 상자에 뒀어.
#give.thanks
고마워. {item} {n}개 받았어.
{item} 잘 받았어. 필요했던 거야.
고마워. {item} 가방에 넣었어.
{item:이네}. 고마워.
고마워. {n}개는 구하러 안 가도 되겠네.
{item:은} 나도 마침 필요했어.
고마워. 나머지는 천천히 줘도 돼.
{item:은} 조금씩 나눠 줘도 돼.
직접 건네주니 편하네.
{item} {n}개 들어왔어. 나머지도 필요하긴 해.
#give.needed
{item:이네}. 딱 필요했던 거야.
타이밍 좋네. {item:이} 딱 모자랐거든.
{item} 모자란 만큼 받았어. 고마워.
{n}개면 충분해. 고마워.
{item:은} 이만큼이면 돼. 고마워.
{item} 구하러 갈 일 하나 줄었네.
{item} 필요한 만큼 다 받았어.
{item} 챙겨 줘서 고마워. 찾으러 다닐 뻔했네.
덕분에 {item} 문제는 해결됐어.
{item} 한 번에 다 줬네. 잘 쓸게.
#give.useless
그건 이제 필요 없어졌어. 고마워.
그건 네가 갖고 있어도 돼.
지금은 안 줘도 돼.
괜찮아. 그건 네가 써.
아까는 필요했는데 지금은 아니야.
마음만 받을게. 이번엔 됐어.
안 받았어. 그건 아직 네 가방에 있어.
지금은 더 받을 게 없어.
#give.full
가방이 꽉 찼어. 못 받겠다.
자리가 없어. 내 가방 좀 볼래?
> 꺼내 갈게 [trade] = 여기서 덜어 내면 돼.
> 다음에 = 지금은 더 못 받겠네.
더는 못 들어. 마음만 받을게.
내 가방에 {item} 넣을 자리가 없네.
내 가방부터 비워야 받을 수 있어.
{item} 받으려면 내 짐부터 좀 덜어야겠네.
내 가방이 꽉 차서 {item:은} 못 받았어.
가방이 이럴 때만 작네.
내 가방에 자리 생길 때까지 {item} 좀 갖고 있어 줘.
> 알았어 = 고마워.
> 짐 좀 덜자 [trade] = 내 짐도 여기서 꺼낼 수 있어.
#give.none
네 가방에 {item:이} 없네. 괜찮아.
{item} 생기면 그때 줘도 돼.
지금은 건넬 {item:이} 없나 봐.
빈손으로 와도 괜찮아.
{item:은} 지금 당장 안 줘도 돼.
> 나중에 줄게 [later] = 당분간은 다시 안 물을게.
> 찾아볼게 [trade] = 양쪽 가방을 다 볼 수 있어.
네 쪽에도 없으면 다른 데서 구해야겠네.
{item} 가지러 일부러 돌아갈 필요는 없어.
나도 없고 너도 {item:이} 없네.
#give.far
너무 멀어. 내가 갈까?
> 받으러 와 [give] = 받으러 네 쪽으로 갈게.
> 내가 가까이 갈게 = 가까워지면 직접 건넬 수 있어.
> 나중에 [later] = 그래. 이 얘긴 좀 미룰게.
여기선 손이 안 닿아.
30미터 안으로 와 주면 받을 수 있어.
그 거리면 직접 받긴 힘들어.
좀 더 가까이서 받을게.
손으로 건네려면 좀 붙어야 해.
다음에 마주치면 줘도 돼.
무전으로는 물건을 못 받아. 가까이서 줘.
#ask.item
혹시 {item} 남는 거 있어? {n}개쯤 필요해.
> 지금 줄게 [give] = 고마워. 들 수 있는 만큼 받을게.
> 나중에 [later] = 한동안은 {item} 얘기 안 할게.
{item:을} 기다리는 중이야. 네 가방에 있는 것 같은데.
부탁 하나만. {item} {n}개만 줄 수 있어?
> 가져가 [give] = 고마워. 잘 받을게.
> 지금은 안 돼 [later] = 그래. 당분간 안 물을게.
{item:이} 좀 필요해. 남는 거 있어?
> 여기 있어 [give] = 고마워. 필요한 만큼만 받을게.
> 나도 모자라 [later] = 알았어. 당분간은 안 물어볼게.
아직 {item:이} 모자라.
{item:이} 필요해. 한꺼번에 다 안 줘도 돼.
{item} 안 쓸 거면 나한테 줄래?
> 가져가도 돼 [give] = 그럼 {item} 좀 나눠 받을게.
> 내가 쓸 거야 [later] = 네 몫이구나. 한동안 안 물을게.
{item} {n}개가 모자라. 전부는 아니어도 돼.
가까이 있네. 지금 {item} 좀 받을 수 있어?
> 나눠 줄게 [give] = 모자란 데 보탤게.
> 지금은 곤란해 [later] = 그래. 이건 좀 있다가.
#ask.item.far
{item:이} 아직 안 들어와. {n}개쯤 모자라.
지금 {item:이} 없어서 일이 막혔어.
{item} 구하는 중이야. 그쪽에 좀 있어?
> 구해 올게 = 고마워. 만나면 줘.
> 아직 없어 [later] = 그럼 당분간은 묻지 않을게.
> 받으러 와 [give] = {item} 받으러 갈게.
{item} 구하는 데 시간이 좀 걸리네.
{item:이} 오면 일이 좀 풀릴 텐데.
{item} 좀 나눠 받을 수 있을까?
> 구하는 중이야 = 고마워. 천천히 해.
> 여유가 없어 [later] = 네 몫도 빠듯하구나. 이 얘긴 미룰게.
> 가져가도 돼 [give] = 알았어. 직접 받으러 갈게.
{item} 기다린 지 좀 됐어.
{item} {n}개가 필요해.
{item} 때문에 기다리는 중이야.
> 내가 챙길게 = 고마워. 만나면 받을게.
> 좀 더 기다려 [later] = 알았어. 당분간은 재촉 안 할게.
> 이제 있어 [give] = 그럼 그쪽으로 받으러 갈게.
#coop.use
네 {item} 나눠 쓰니 편하네.
네 쪽에서 {item} 받았어. 고마워.
네가 만든 {item} 잘 쓰고 있어.
{item:은} 네 공장에서 받아 쓰면 되겠다.
네 {item} 좀 끌어다 쓸게.
네 공장 덕에 {item} 구할 데가 생겼어.
네가 둔 {item} 덕 좀 봤어.
#coop.tail
네 {item} 벨트 끝이 놀길래 내 물류탑에 이었어.
{item:은} 네 벨트 끝에서 받을게.
네 벨트에 남던 {item}, 이제 물류탑으로 보내.
{item} 벨트가 꽉 차 있길래 끝에 벨트를 더 이었어.
네 {item} 벨트 끝에 물류탑을 하나 이었어.
{item} 쌓이던 벨트 있지. 거기 남는 걸 쓸게.
벨트 끝에 남는 {item} 좀 나눠 쓸게.
네 {item} 벨트는 안 건드렸어. 끝에만 이었어.
#coop.skip
{item:은} 더 늘릴 필요 없어 보여.
{item:은} 네 공장으로 충분해. 따로 안 지을게.
네가 {item} 공장을 벌써 지어 놨네. 일이 줄었어.
{item:은} 지금 나오는 양으로도 남겠어.
네 덕에 {item} 공장 자리는 아꼈어.
{item:은} 네 걸 같이 쓸게. 두 번 지을 필요 없잖아.
#coop.extend
네 공장에서 나오는 {item:을} 빼고 모자란 만큼만 지을게.
네 {item} 공장만으론 조금 모자라네. 내가 더 지을게.
네 공장 걸 합쳐도 {item:이} 모자라.
{item:이} 나오는 속도가 필요한 만큼엔 못 미치네.
{item:은} 모자란 만큼만 내가 더 만들게.
{item} 생산을 나눠 맡으면 되겠다.
네가 만드는 {item:은} 양이 아슬아슬하네. 좀 보탤게.
{item:은} 네가 지은 데에 조금만 보태면 되겠어.
#repair.left
내가 지은 건물 {n}개는 못 치웠어. 그냥 둘게.
{item:은} 못 치웠어. 남은 {n}개는 그대로 둘게.
치우다가 {n}개가 남았어. {item:은} 못 치우겠더라.
{item:은} 못 치우겠어. 그 자리에 그냥 둘게.
내 건물 {n}개를 못 치웠어. 걸리적거리면 네가 치워도 돼.
{item:은} 못 치웠어. 그냥 둘 테니 네가 써도 돼.
내 건물 철거는 여기까지 할게. {n}개는 못 치웠어.
다 치우진 못했어. {item} 근처에 {n}개 남았어.
#land.full
{what:을} 놓을 자리가 안 보이네.
{what} 들어갈 자리를 못 찾았어.
{what:을} 놓기엔 땅이 좀 좁아.
{what:을} 놓으려면 빈 땅이 좀 더 필요해.
땅이 없어서 {what:을} 못 놓고 있어.
{what} 하나 들어갈 만한 빈터가 없네.
#land.idle
{item:이} 모자라서 지금은 지을 게 없네.
{item:이} 좀 더 있어야겠네. 당장은 지을 게 없어.
{item:이} 모자라서 다음 공장은 아직 못 지어.
{item:이} 더 있어야 다음 공장을 지을 수 있어.
{item:이} 부족해서 건설은 잠시 쉬고 있어.
{item:이} 없어서 막혔어. 당장 지을 게 없네.
{item:이} 들어올 때까지 쉬고 있어.
{item} 쓸 데는 많은데 양이 모자라.
{item:이} 부족해서 지금은 손이 비네.
#coop.jam
{item:이} 꽉 차서 기계가 멈췄어. 그래서 {what:이} 안 나와.
{what:이} 모자란데, 같이 나오는 {item:이} 넘쳐. 더 지어도 소용없어.
{what} 공장은 더 안 늘릴게. {item} 둘 데가 없거든.
{item:이} 빠져야 {what:이} 나와. 지금은 꽉 찼어.
{what:이} 부족해. {item:을} 쓰는 공장이 생기면 풀릴 거야.
같은 기계에서 {item:이} 같이 나와. 그게 가득 차서 {what}도 막혔어.
{item:이} 넘치는 동안은 {what:을} 더 뽑기 어려워.
{what} 만들 기계는 충분해. {item:이} 안 빠져서 놀고 있어.
#coop.fixed
{item} 넣어 준 데가 다시 돌기 시작했어.
네가 {item} 넣어 준 덕에 다시 돌아.
기계가 다시 돌아가. {item:이} 계속 들어오면 더 좋고.
{item} 모자라던 곳 봤어? 지금은 일하더라.
> 봤어 = 일단 멈춰 있던 건 풀렸지.
> 못 봤어 = {item} 넣으니까 다시 돌더라.
{item} 넣으니까 다시 도네. 얼마나 갈지는 모르겠어.
#coop.power
발전기를 더 세웠어. 네 공장 전기도 좀 넉넉해지면 좋겠네.
네 전력망에 발전기를 더 붙였어.
네 전력망에 발전기를 보탰어. 이제 좀 덜 빠듯하겠네.
같이 쓸 전기를 늘리려고 발전기를 더 세웠어.
네 전력망에 내 발전기도 붙였어. 둘이 나눠 맡는 셈이네.
네 전력망에 발전기를 세웠어. 전기는 같이 쓰는 게 편하지.
#coop.link
끊겨 있던 전력망을 이어 놨어.
따로 떨어진 전력망을 큰 쪽에 붙였어.
발전기를 더 지을 일은 아니었어. 끊긴 전력망만 이었어.
전력망이 중간에 끊겨 있더라. 다시 이었어.
꺼져 있던 쪽에도 이제 전기가 들어가.
떨어져 있던 기계들도 이제 같은 전력망이야.
전력망이 둘로 갈라져 있었어. 다시 하나야.
금방 되는 일이라 끊긴 전력망을 바로 이었어.
#coop.station
{item} 나르는 건 드론한테 맡겨도 되겠다.
{item:은} 내가 드는 것보다 드론이 나르는 게 빨라.
드론이 {item:을} 나르니까 걸어 다닐 일이 줄겠어.
네 물류탑이랑 {item:을} 같이 쓰고 있어.
네 물류탑이랑 내 물류탑 사이로 드론이 다녀.
{item:은} 드론이 나르고 있어.
물류탑끼리 {item} 주고받고 있어.
{item:을} 드론이 나르니까 벨트 놓을 자리를 아꼈어.
#player.build
{what} 놓는구나.
> 같이 지어 줘 [build] = 응. 네가 놓은 것부터 지을게.
뭐 짓는 거야?
> 연구 단지 = 큐브가 많이 오가겠네.
> 아직 실험 중 = 자리가 맞나 보는 중이구나.
{what:이구나}. 그것도 필요하지.
둘이 지으니까 공장이 빨리 크네.
{what:은} 뭘로 이을 거야?
> 벨트로 = 그럼 벨트 놓을 자리도 남겨 둬야겠네.
> 물류탑으로 = 멀리까지 보낼 수 있겠어.
> 아직 몰라 = 자리부터 잡는 거구나.
{what} 들어올 자리가 여기였구나.
저기에도 지을 수 있구나.
{what} 옆에 하나 더 놓을 거야?
> 더 놓을래 = 그럼 땅을 좀 더 써야겠네.
> 하나만 = 그래. 하나면 되는구나.
{what} 옆에 벨트 놓을 자리는 남겨 둬.
나도 공장 하나 맡을까?
> 목표 보자 [goal] = 여기서 만들 물건을 고르면 돼.
> 내가 할게 = 그래. 필요하면 불러.
지을 재료는 충분해?
> 가방 좀 보자 [trade] = 그래. 필요하면 내 것도 가져가.
> 구해 올 게 있어 [goal] = 모아 올 물건이랑 수량을 정하면 돼.
> 다 있어 = 그럼 다행이고.
#player.build.power
{what} 놓네. 전력은 많을수록 좋지.
전력 챙기는구나. 그거 중요해.
전기는 모자란 것보단 남는 게 나아.
{what} 하나 더 있으면 든든하지.
여기 전기는 어디에 쓸 거야?
> 새 공장 = 그럼 넉넉히 지어 두는 게 좋겠네.
> 그냥 여유로 = 남겨 두면 언젠가 쓰지.
{what} 놓을 때 간격 잡는 게 은근히 일이야.
{what:은} 여기 두면 주변에 전기 잇기 편하겠네.
전력은 좀 어때?
> 조금 모자라 [power] = 그럼 내가 발전기를 보태 볼게.
> 넉넉해 = 잘됐네.
#player.build.belt
벨트는 늘 모자라더라.
그 벨트 어디까지 가?
> 바로 옆 = 그럼 금방 끝나겠네.
> 광산까지 = 꽤 길겠네. 벨트 넉넉히 챙겨.
> 일단 여기까지 = 끝은 나중에 잇는구나.
벨트는 똑바로 놓을 자리 찾는 게 일이더라.
저 벨트로 뭘 나를지 궁금하네.
벨트랑 기계 사이가 너무 멀면 분류기가 안 닿아.
이 벨트엔 한 종류만 실을 거야?
> 하나만 = 그게 안 막히고 편하지.
> 섞어서 = 그럼 분류기에 필터를 걸어야겠네.
벨트 놓는구나. 넉넉히 들고 왔어?
> 넉넉해 = 그럼 걱정 없네.
> 좀 모자라 [trade] = 내 가방에 있나 보자.
벨트를 깔아 두면 들고 나를 일이 줄지.
#player.build.sorter
분류기는 작은데 손은 제일 많이 가지.
분류기네. 필터는 필요 없고?
> 한 종류야 = 그럼 섞일 일은 없겠네.
> 걸어야 돼 = 분류기를 눌러서 물건을 고르면 돼.
분류기는 화살표 쪽으로 옮겨. 거꾸로 달지 않게 봐.
분류기로 벨트 두 줄을 이을 수도 있어.
{what:은} 전기가 닿아야 움직여.
저 분류기는 뭘 옮길 거야?
> 재료 = 기계가 놀진 않겠네.
> 완성품 = 쌓이기 전에 빼 줘야지.
분류기는 거리가 짧을수록 빨라.
{what:은} 작아서 빠뜨리기 쉬워.
#player.build.smelter
제련기네. 주괴는 늘 모자라니까.
{what}에 넣을 광석은 어디서 가져와?
> 광산에서 = 광석이 바로 오겠네.
> 물류탑에서 = 그럼 먼 광산 것도 쓸 수 있겠네.
제련기는 한 줄로 길게 놓는 게 편하지.
이번엔 뭘 녹일지 궁금하네.
제련기가 늘면 광석 벨트부터 모자라더라.
제련기는 딱 붙여 놓으면 자리를 아껴.
여기서 나온 주괴는 바로 옆에서 쓸 거야?
> 모아서 보낼래 = 한 번에 많이 실을 생각이구나.
> 바로 쓸 거야 = 그럼 벨트가 짧아서 좋겠네.
제련소는 광산 옆이 편할 때가 많아.
#player.build.assembler
{what:은} 여기다 놓는구나.
{what:으로} 뭐 만들 거야?
> 부품 = 그럼 또 다른 기계로 들어가겠네.
> 건물 = 손으로 만드는 것보단 낫지.
> 아직 고민 중 = 천천히 정해. 만들 물건은 나중에도 바꿀 수 있어.
재료가 여러 가지면 벨트가 복잡해지지.
여기서 만든 건 어디로 보낼 거야?
> 상자로 = 여기에 모아 두는구나.
> 벨트로 = 끝에서 막히지만 않으면 되지.
> 옆 기계로 = 분류기 하나면 이어지겠네.
공장 짓는 거 구경 중이야.
재료가 늘면 분류기 다는 게 일이더라.
손으로 만들던 걸 기계한테 맡기는 거야?
> 손이 너무 가 = 잘 생각했어. 손으로는 한참 걸려.
> 양을 늘리려고 = 그럼 재료도 더 들어와야겠네.
기계가 늘면 전기도 더 먹어. 전력도 한번 봐.
#player.build.chem
여기선 플라스틱 만들 거야?
> 플라스틱 맞아 = 그럼 정제유랑 흑연이 필요하겠네.
> 다른 거야 = 그래. 만들 수 있는 게 여러 가지니까.
화학 공장은 재료 챙기는 게 까다로워.
{what} 놓는구나. 뭘 만들지 궁금하네.
물이 들어가는 거면 바다에서 가까운 게 편해.
플라스틱 같은 건 쓸 데가 많지.
원유 정제소 근처에 놓으면 정제유 받기 편해.
{what:은} 자리를 꽤 차지해.
{what} 옆에 저장 탱크도 둘 거야?
> 둘 거야 = 그럼 좀 남아도 안 막히겠네.
> 안 둘래 = 그럼 나오는 대로 써야겠네.
#player.build.lab
연구소 짓는구나.
여긴 큐브를 만들 데야, 연구할 데야?
> 만들 데 = 그럼 재료 들어올 벨트가 있어야겠네.
> 아직 몰라 = 나중에 정해도 돼.
> 연구할 데 = 그럼 큐브만 잘 들어오면 되겠네.
연구소는 위로 쌓을 수 있어서 자리를 덜 차지해.
연구소를 쌓으면 전기도 그만큼 더 들어.
큐브가 여러 색이면 연구소 앞이 벨트로 꽉 차더라.
큐브를 여기로 다 모을 거야?
> 다 모을래 = 벨트 놓을 자리가 넉넉해야겠네.
> 색마다 따로 = 그럼 벨트가 덜 엉키겠네.
연구소 놓는 김에 기술도 볼래?
> 연구 창 열어 [tech] = 지금까지 열린 기술도 여기 보여.
> 연구 맡길게 [goal] = 목표에서 연구할 기술을 정할 수 있어.
> 자리만 잡았어 = 그래. 다 짓고 봐도 늦지 않아.
연구소가 늘면 큐브도 빨리 줄어. 넉넉히 만들어야 해.
#player.build.station
{what} 놓는구나. 이제 좀 편해지겠다.
{what:은} 가까이서 보면 꽤 커.
이제 여기로 물건이 모이겠네.
여기서 물건을 어디까지 보낼 거야?
> 행성 안에서 = 그럼 화물 드론이면 되겠네.
> 다른 행성까지 = 그럼 화물선도 넣어야겠네.
화물 드론은 이 물류탑에 넣을 거야?
> 여기 넣을래 = 그럼 충전할 전기도 넉넉해야겠네.
> 받기만 해 = 그럼 보내는 쪽에 드론이 있어야 해.
물류탑이구나. 뭘 나를 거야?
> 원료 = 그럼 양이 꽤 많겠네.
> 부품 = 공장 여러 군데가 편해지겠네.
> 여러 가지 = 탑 하나에 넣을 종류는 정해져 있어. 잘 골라.
물류탑은 전기를 꽤 먹어. 충전될 때까지 좀 기다려야 해.
물건을 보낼지 받을지는 물류탑을 눌러서 정하면 돼.
#player.build.turret
싸울 준비하는 거야?
> 대비만 해 둘래 = 그래. 안 쓰게 되면 제일 좋지.
> 먼저 칠 거야 = 조심해. 난 싸움은 못 도와줘.
포탑 쓸 일이 없으면 제일 좋은데.
포탑 놓는 거 봤어.
거기서 쏘면 내 머리 위로 날아가겠는데.
방어선 잡는 중이야?
> 여기까지 = 그럼 이 안쪽은 좀 안전하겠네.
> 한 대만 = 한 대로 충분하면 좋겠네.
포탑끼리 사정거리가 겹치면 든든하지.
포탑을 놓는 거 보니 지킬 게 있나 보네.
포탑은 공격받기 전에 지어 두는 게 낫지.
#player.build.storage
물건 둘 데가 하나 늘겠네.
저장고는 늘 하나 더 필요하더라.
{what}에 뭐 모아 둘 거야?
> 건물 재료 = 다음에 지을 때 꺼내기 좋겠네.
> 남는 물건 = 그럼 벨트가 덜 막히겠네.
모아 두면 공장이 멈춰도 한동안은 버티겠네.
{what:이} 가까이 있으면 물건 꺼내기 편하지.
공장이랑 이어 두면 {what:이} 알아서 찰 거야.
짐 정리 중이야?
> 가방 좀 보자 [trade] = 내 가방에서도 꺼내 옮길 수 있어.
> 비축하는 중 = 넉넉히 모아 두면 좋지.
#player.build.miner
{what} 놓는 거 봤어.
여기서 바로 가공할 거야?
> 바로 옆에서 = 벨트가 짧아서 좋겠네.
> 그대로 보낼래 = 그럼 실어 나를 길이 필요하겠네.
원료 캐는 데까진 전선을 길게 끌어야 할 때가 많지.
{what} 나오는 쪽에 벨트 놓을 자리는 남겨 둬.
여기 자원도 쓸 생각이구나.
원료부터 챙기는구나. 순서가 맞아.
원료는 됐네. 그걸로 뭐 만드는 공장은 내가 지을까?
> 맡길게 [goal] = 만들 물건을 여기서 골라 줘.
> 내가 할게 = 그래. 필요하면 불러.
{what} 하나 늘었네. 원료는 많을수록 좋지.
#player.build.launcher
{what:은} 전기를 많이 먹어. 넉넉히 준비해.
이제 쏘는 건가. 하늘 볼 일이 생겼네.
한 번 쏘려면 땅에서 준비할 게 많지.
쏘는 걸 가까이서 한번 보고 싶네.
{what:은} 쏠 게 떨어지면 그냥 쉬어. 계속 채워 줘야 해.
쏘기 전에 스피어 설계부터 있어야 해.
여기서 쏠 건 어디서 만들어?
> 근처 공장 = 가까워서 편하겠네.
> 다른 행성 = 그럼 화물선이 바쁘겠네.
{what} 옆에 서면 내가 꽤 작아 보이겠다.
스피어 설계는 해 놨어?
> 같이 보자 [sphere] = 지금 설계는 여기 있어.
> 아직 없어 = 쏘기 전에 하나 그려 둬.
#player.blueprint
한 번에 {n}개나 놓네. 드론들 바쁘겠다.
건물 {n}개를 다 지으려면 좀 걸리겠다.
한꺼번에 {n}개라니. 구경할 만하네.
{n}개를 한 번에 놓네. 통이 크다.
{n}개 지을 재료는 다 있어?
> 있어 = 그럼 금방 올라가겠네.
> 좀 모자라 [trade] = 내 가방에 있나 보자.
#player.blueprint.done
{n}개 다 지었네. 깔끔해.
하나도 안 빠지고 다 지어졌네.
아까 놓은 거 다 지어졌어.
다 지었네. 이제 잘 도는지 보면 되겠다.
드론들이 {n}개를 다 지었네.
{n}개 건설 끝났어. 수고했어.
#player.removes.own
많이 치우니까 땅이 넓어 보이네.
허무는 것도 일이지.
{n}개 철거했네. 새로 지으려고?
> 새로 지을래 = 이번엔 더 잘 나오겠네.
> 그냥 비울래 = 빈 땅도 쓸모가 있지.
여기 치우는 거구나.
고치는 것보다 새로 짓는 게 빠를 때도 있지.
{n}개나 치우면 가방이 꽉 차겠는데.
다시 지을 땐 간격을 좀 넓게 잡아 봐.
{n}개나 치웠네. 속 시원하겠다.
#player.removes.mine
어, 내가 지은 {what} 없어졌네.
{what} 철거한 거 봤어.
내가 지은 {what} 치웠네. 그 자리 비워 둘까?
> 비워 둬 [keep] = 그래. 거긴 다시 안 지을게.
> 도로 놔 줘 [restore] = {what} 원래 자리에 다시 지을게.
내가 지은 {what} 치웠구나. 괜찮아.
{what} 있던 자리에 뭐 지을 거야?
> 내가 쓸게 [keep] = 그래. 거긴 네가 써.
> 원래대로 해 [restore] = 알았어. {what} 다시 지을게.
내가 지은 것도 필요하면 치워도 돼.
치운 {what:은} 다른 데 쓰면 되지.
{what} 있던 자리가 비었네. 다시 지을까?
> 그대로 둬 [keep] = 알았어. 비워 둘게.
> 다시 지어 [restore] = 응. 같은 자리에 다시 지을게.
#player.removes.many
내가 지은 걸 많이 치웠네. 새로 지을 게 있나 봐.
내가 지은 것 중에 {n}개가 없어졌어.
내 건물 {n}개가 없어졌어. 다시 지을까?
> 비워 놔 [keep] = 알았어. 그대로 비워 둘게.
> 다시 지어 [restore] = 응. 없어진 것부터 다시 지을게.
내 건물 {n}개 치웠네. 자리가 필요했어?
> 이대로 둘래 [keep] = 알았어. 다시 안 지을게.
> 도로 지어 줘 [restore] = 그럼 다시 지을게.
내가 지은 것도 걸리적거리면 치워도 돼.
내 건물을 {n}개나 치웠네. 그 자리에 뭐가 들어올지 궁금하다.
한꺼번에 치우면 가방이 금방 차더라.
내 건물 {n}개를 치웠네. 괜찮아, 다른 데 지으면 돼.
#repair.start
없어진 {what}만 다시 지을게.
원래 있던 자리에 {what} 다시 놓는 중이야.
{what} 다시 놓고 잘 도는지 볼게.
공장에 {what} 하나가 빠져 있더라. 고칠게.
{what:이} 없어졌길래 다시 놓으려고.
> 그냥 비워 둬 [keep] = 그럼 {what:은} 안 놓을게.
> 다시 채워 줘 [restore] = 응. {what} 다시 놓을게.
{what} 있던 자리에 다시 짓는 중이야.
> 거긴 놔둬 [keep] = 알았어. 거긴 안 고칠게.
> 계속해 [restore] = 응. 원래대로 고칠게.
#repair.yield
{what:은} 거기 다시 안 놓을게.
알았어. {what} 있던 자리는 안 건드릴게.
{what} 자리는 비워 둘게. 네가 써.
{what} 있던 데는 편하게 써.
{what} 고치는 건 그만할게. 네가 치운 거니까.
{what} 있던 자리에 다른 거 지어도 돼.
#link.lost
{item} 만들던 공장이 없어졌네. 다른 자리에 다시 지을게.
{item} 만들던 공장이 없어졌어. 쓰는 데가 있어서 다시 지을게.
다음 공장에 {item:이} 필요해. 없어진 공장은 다른 데 다시 지을게.
{item} 공장 있던 자리는 비워 두고 다른 데 지을게.
{item} 쓰는 공장만 남았네. 만드는 공장도 다시 지을게.
{item} 쓸 곳은 있는데 만드는 데가 없어졌어. 새로 지을게.
없어진 {item} 공장, 다른 자리 찾아서 다시 지을게.
#repair.setup
{what} 설정이 비어 있길래 맞춰 뒀어.
{what} 설정을 이 공장에 맞게 바꿨어.
{what} 설정은 내가 해 뒀어.
{what}에 원래 설정을 넣었어.
{what} 설정, 전처럼 맞춰 놨어.
{what} 설정이 잘못돼 있길래 고쳤어.
#repair.given
{what} 네가 다시 놨네. 그대로 쓸게.
{what} 다시 놔 줬구나. 고마워.
네가 {what:을} 먼저 고쳤네. 덕분에 편해.
고치러 가려던 참인데 벌써 {what:이} 있네.
빠졌던 {what:이} 돌아왔네. 덕분에 일 하나 줄었어.
#repair.done
{what} 다 고쳤어.
없어졌던 {what:은} 내가 다시 놨어.
{what} 복구했어.
{what} 다시 놨어. 잘 도는지는 좀 봐야지.
{what} 원래대로 돌려놨어.
빠져 있던 {what} 다시 채웠어.
#player.upgrades.mine
{what} 업그레이드했네. 고마워.
{what} 좋아졌네. 잘 쓸게.
업그레이드 봤어. 이런 건 환영이야.
{what} 더 좋은 걸로 바꿔 줬네. 고마워.
내 {what} 업그레이드해 줬네. 더 빨라지겠다.
내가 지은 것까지 챙겨 줬네. {what} 잘 쓸게.
#player.changes.mine
내 {what} 설정 바꾼 거 봤어.
{what} 설정 바꿨구나. 알았어.
{what} 설정 바꿨네. 따로 쓸 데가 있구나.
{what:은} 네가 바꾼 대로 둘게.
{what:은} 이제 네가 쓰는 걸로 알고 있을게.
#player.changes.one
네가 설정 바꾼 건물은 네가 써. 나머지는 내가 볼게.
설정 바꾼 건물은 네 걸로 칠게.
바꾼 건물은 네가 쓰고, 나머지는 내가 계속 돌릴게.
네가 바꾼 건물은 내 계산에서 뺐어.
네가 바꾼 설정은 그대로 둘게.
만드는 물건이 바뀌었네. 그 건물은 네가 쓰는 걸로 알게.
#work
{what} 하나 지었어.
방금 {what} 지었어. 거기서 보여?
> 잘 보여 = 그럼 멀리서도 찾기 쉽겠네.
> 안 보여 = 가까이 오면 보일 거야.
이 자리에 {what} 지었어.
{what} 지었더니 빈 땅이 또 줄었네.
이번엔 {what} 지었어.
{what} 놓으니까 이제 좀 공장 같네.
{what} 세웠어. 네가 써도 돼.
#work.power
{what} 하나 더 세웠어.
{what:은} 여기 지었어.
{what} 놓느라 땅을 좀 썼어.
{what} 세웠어. 전선이 잘 닿는지 봐야지.
{what} 근처에 뭐 지을 거 있어?
> 기계 몇 대 = 전기가 가까우니 편하겠네.
> 비워 둘래 = 그래. 비어 있어도 괜찮지.
전기 쓸 데가 늘어서 {what} 더 지었어.
전력망에 {what:을} 더 붙였어.
#work.belt
벨트 좀 깔았어.
{what:으로} 길 하나 이었어.
벨트 깔았어. 이제 이쪽으로 물건이 지나갈 거야.
내 벨트가 길을 막으면 위로 넘겨서 지어도 돼.
벨트는 놓아도 놓아도 모자라네.
벨트 깔았어. 이제 들고 나를 일이 줄겠다.
벨트 깔았어. 물건은 아직 안 실었어.
{what:을} 조금 더 이었어.
벨트 이었어. 이제 물건이 잘 오는지 보면 돼.
#work.sorter
분류기 달았어. 방향은 안 틀렸겠지.
{what} 방금 달았어.
분류기 붙였어. 이제 물건을 집어 올 거야.
분류기 다니까 손으로 넣을 일이 줄겠어.
{what} 달았어. 딱 닿는 거리네.
{what:은} 볼수록 작네.
분류기 하나 달았어. 나보단 부지런하겠지.
분류기는 달고 돌아서면 잘 안 보여.
#work.smelter
{what} 하나 세웠어.
{what} 놨어. 이제 광석만 오면 돼.
{what} 놨어. 여기서 재료를 녹일 거야.
제련기가 늘어서 자리가 꽤 차네.
{what} 세웠어. 주괴 빼낼 벨트도 놔야지.
{what} 놓으니까 공장 느낌 나네.
{what:은} 전기를 꽤 먹어. 전력도 봐야겠다.
새 제련기야. 뜨거우니까 조심해.
제련기 놨어. 이제 손으로 안 녹여도 되겠다.
#work.assembler
{what} 세웠어. 부품 만드는 데 쓸 거야.
{what} 놨어. 손으로 만들 일이 좀 줄겠지.
{what} 자리 잡느라 땅 좀 썼어.
여기다 {what} 놨어. 네가 써도 돼.
기계는 놨어. 이제 재료만 오면 돼.
여기 {what} 더 늘릴 생각 있어?
> 더 늘릴 거야 = 그럼 옆자리는 비워 두는 게 좋겠네.
> 이걸로 충분해 = 그래. 이 정도면 되겠지.
{what} 놨어. 재료 넣을 분류기도 달아야지.
{what} 세웠어. 다 만든 거 빼낼 벨트도 있어야지.
#work.chem
{what} 지었어. 재료가 꽤 들어가겠네.
{what} 옆에는 저장 탱크가 있으면 편하지.
{what} 지었어. 재료마다 벨트를 따로 놔야 해.
여기 {what} 놨어.
{what} 세웠어. 전기만 닿으면 돼.
{what} 옆에 뭐 지을 생각 있어?
> 탱크 하나 = 남는 걸 모아 두기 좋겠네.
> 아직 없어 = 그래. 천천히 생각해.
{what} 놨어. 냄새는 안 나네. 다행이야.
{what:은} 덩치가 꽤 크네.
#work.lab
연구소 하나 지었어.
연구소는 높아서 멀리서도 찾기 쉬워.
연구소 세웠어. 이제 큐브 들어올 벨트를 이어야지.
연구소 지었어. 전기가 좀 들겠네.
큐브 중에 무슨 색이 제일 좋아?
> 파란색 = 제일 먼저 만드는 색이네.
> 보라색 = 만들기 까다로운 색인데.
> 전부 다 = 그럼 다 만들어야겠네.
연구소 지었어. 안에 들어가 볼 순 없지만.
연구소 지었어. 위로 더 쌓을 수도 있어.
#work.station
{what} 세웠어. 멀리서도 보이겠네.
{what} 놓느라 땅을 좀 넓게 썼어.
{what} 세우고 보니 내가 참 작다.
{what} 지었어. 이제 물건은 드론이 날라 줄 거야.
{what} 지었어. 빈 칸은 네가 써도 돼.
{what} 세웠어. 충전될 때까지는 좀 기다려야 해.
{what:은} 전기를 많이 먹어. 그래도 들고 나르는 것보단 낫지.
#work.turret
{what:을} 세웠어. 쓸 일은 없으면 좋겠다.
포탑 하나 놨어. 혹시 모르니까.
{what} 놨어. 이 근처까지는 닿을 거야.
공장 지키려고 {what} 지었어.
{what} 세웠어. 옆에 더 놓을 생각 있어?
> 몇 대 더 = 많을수록 든든하지.
> 여기까지만 = 그래. 이걸로 막아 보자.
포탑 세우니까 조금 든든하네.
{what:이} 있으니 일할 때 마음이 좀 놓이네.
#work.storage
{what} 하나 놨어. 너도 써도 돼.
물건 넣어 둘 {what} 지었어.
{what} 지었어. 위에 더 쌓을 생각 있어?
> 위로 쌓을래 = 그럼 땅을 아끼겠네.
> 하나면 돼 = 그래. 모자라면 그때 쌓지 뭐.
{what} 놨어. 내 가방보단 많이 들어가.
{what} 놨어. 이제 벨트를 이어야지.
{what:이} 생겼으니 가방을 좀 비워야겠다.
{what} 놨어. 가득 차면 그때 또 짓지 뭐.
#work.miner
{what} 놨어. 여기서 원료를 좀 구하려고.
{what} 자리 잡느라 땅 모양을 한참 봤어.
{what} 지었어. 나오는 걸 나를 벨트도 놔야지.
직접 캐기 귀찮아서 {what} 놨어.
{what} 놨어. 전기가 닿는지 봐야지.
{what} 놨어. 여기서 나오는 거 너도 쓸래?
> 내 건 따로 있어 = 그래. 그럼 내가 쓸게.
> 나도 쓸게 = 응. 네 벨트를 이어도 돼.
{what} 세웠어. 얼마나 나오는지는 좀 봐야지.
{what} 하나 놨더니 여기도 시끄러워지겠네.
#work.launcher
여기서 쏘려고 {what} 세웠어.
{what} 세웠어. 쏠 걸 실어 오는 게 또 일이네.
{what} 지었어. 쏘려면 아직 좀 남았어.
{what} 놓고 나니 자꾸 하늘을 보게 되네.
{what:은} 전기를 꽤 먹어. 발전소도 봐야겠다.
{what} 지었어. 거기서도 보여?
> 잘 보여 = 크긴 하지.
> 안 보여 = 가까이 오면 보일 거야.
{what} 세웠어. 스피어 설계에 맞춰서 쏠 거야.
{what:으로} 쏘는 거, 은근히 기다려지네.
#work.other
{what} 여기 지었어.
방금 {what} 세웠어.
{what} 지어 놨어. 필요하면 써.
{what} 놓으니 풍경이 좀 달라졌네.
{what:은} 너도 써도 돼.
{what} 지었어. 나중에 옮길 일 없으면 좋겠다.
{what} 하나 지었어. 다음 거 하러 갈게.
{what} 다 지었어. 생각보다 금방이네.
#work.craft
{item} 직접 만드는 중이야. 좀 걸려.
{item} 제작 중이야. 손으로 하는 건 시간이 들어.
{item} 만드는 중이야. 내 가방 볼래?
> 볼게 [trade] = 만드는 동안에도 꺼내 가도 돼.
> 아니 = 그래. 만들고 있을게.
{item} 만드는 데 시간이 꽤 드네.
{item} 만드느라 손이 안 비어.
{item} 손으로 만들다 보면 기계 생각이 나지.
{item} 다 되려면 조금 더 있어야겠어.
{item} 만들면서 다음 일 생각 중이야.
{item} 만들어 줄 기계가 하나 있으면 좋겠네.
{item:은} 일단 내가 손으로 만들고 있어.
{item} 다 될 때까지 기다리는 것도 일이네.
{item} 기다리는 김에 잠깐 얘기할까?
> 얼마나 걸려 = 손으로 만드는 거라 좀 걸려.
> 조용히 해 줘 [quiet] = 응. 말을 줄일게.
{item} 만드는 법은 이제 외웠어.
직접 만들면 재료가 얼마나 드는지 실감이 나.
{item} 만드는 동안에도 동료 창은 열 수 있어.
#work.gather
{item} 좀 모으고 있어.
{item} 찾으러 나왔어.
{item:은} 직접 모으는 중이야.
{item:은} 직접 가서 구해 오는 수밖에 없네.
먼저 {item}부터 구하고 있어.
재료 찾으러 다니다 보니 길을 다 외우겠어.
이번에 챙길 건 {item:이야}.
지금은 {item} 모으는 게 먼저야.
직접 모으다 보면 채굴기가 그리워져.
{item} 좀 챙겨서 돌아갈게.
{item} 때문에 발품 좀 파는 중이야.
{item} 구하는 동안엔 내가 채굴기야.
#work.fuel
배고프네. 연료 말이야.
연료부터 채울게. 중간에 서면 곤란하니까.
내 연료부터 채우고 있어.
움직이려면 연료가 있어야지. 좀 채울게.
연료 넣는 중이야. 금방 끝나.
나도 연료가 있어야 움직여. 너랑 똑같아.
내 연료가 거의 다 됐어. 그것부터 채울게.
#work.walk
좀 머네. 걸어가는 중이야.
이 행성, 생각보다 넓네.
왔다 갔다 하는 게 일이네.
한참 걸었는데 아직도 가는 중이야.
가는 길이 머니까 생각할 시간은 많네.
이러다 {planet} 한 바퀴 돌겠네.
이 길에 벨트를 깔면 꽤 많이 들겠어.
짐 들고 걷는 것도 이제 익숙해.
멀리 걸을 땐 다리가 두 개 더 있으면 좋겠네.
가는 길에 공장 지을 자리도 보고 있어.
이렇게 멀면 그냥 날아가고 싶어지네.
걷다 보면 행성이 둥글다는 게 실감 나.
#work.stuck
지금 하는 일이 생각보다 오래 걸리네.
아까 시작한 일이 아직도 안 끝났어.
일이 잘 안 풀리네. 조금 더 해 볼게.
하던 일 하나가 계속 발목을 잡네.
같은 일을 한참 붙들고 있네.
하던 일이 한참째 그대로야. 막힌 것 같아.
지금 하는 일이 막혔어. 다른 방법을 찾아볼게.
일은 그대로인데 시간만 잘 가네.
#work.done
그동안 {n}개 지었어. 작은 것까지 다 세서.
> 내 것도 도와줘 [build] = 네가 놓아 둔 것도 있나 볼게.
건물 {n}개 지었어. 손이 꽤 갔네.
건물을 {n}개나 지었는데 말로 하니까 별거 아닌 것 같네.
건물 {n}개 더 지었어. 보러 올래?
> 위치 알려 줘 [mark] = 내가 있는 곳을 화면에 표시했어.
> 괜찮아 = 그래. 나중에 봐.
건물 {n}개 더 지었어. 너도 같이 써.
#fly.first
지금 {planet:으로} 가는 길이야.
{planet:으로} 갈게. 걸어갈 순 없으니까.
우주로 나왔어. {planet}까진 좀 멀어.
{planet}까진 날아가야 해.
목적지는 {planet:이야}. 다녀올게.
{planet} 가는 길, 잘 봐 둬야지.
우주로 나오니까 연료가 신경 쓰이네.
{planet} 가는 길에 별 좀 보겠네.
출발했어. 가는 동안에도 무전은 돼.
#fly.go
{planet:으로} 출발할게.
{planet:으로} 가는 중이야. 잠깐 자리 비울게.
{planet} 가는 길이야. 무전 들려?
> 들려 = 잘 되네. 다녀올게.
> 어디쯤이야 [mark] = 내가 있는 곳을 표시할게.
이번 행선지는 {planet:이야}.
{planet:으로} 가. 연료 좀 들겠네.
이번엔 {planet}에 좀 들를게.
{planet}에 볼일이 있어서 다녀올게.
{planet} 좀 다녀올게. 여긴 부탁해.
#fly.space
우주는 조용하네.
별은 많은데 볼 건 없어.
{planet} 가는 길이 생각보다 머네.
날아가는 김에 별 구경 중이야.
아직 날아가는 중이야. 행성 사이가 넓긴 하네.
멀리 있어도 네 말은 잘 들려.
{planet} 때문에 꽤 오래 날고 있네.
아직 가는 중이야. 우주에선 할 일이 없네.
#fly.land
{planet} 도착했어.
착륙했어. {planet:이야}.
{planet}까지 왔어. 연료 쓴 보람이 있네.
{planet}에 내렸어. 역시 땅이 편하네.
{planet} 오는 길은 이제 알겠어.
{planet:은} 직접 와서 보니 또 다르네.
{planet} 도착. 꽤 오래 날았네.
착륙했어. 여기서도 무전은 잘 돼.
#fly.home
돌아왔어.
왔어. 별일 없었지?
> 그대로야 = 다행이네.
> 바빴어 = 고생했네. 이제 같이 하자.
집에 왔네.
{planet:으로} 돌아왔어.
다녀오니까 역시 여기가 편하네.
다른 행성 일은 끝내고 왔어.
돌아오는 길에 여기 생각이 나더라.
돌아왔어. 여기서 무슨 일 있었어?
> 좀 지었어 = 어쩐지 뭐가 늘었더라.
> 별일 없었어 = 그럼 다행이고.
#player.leaves
다녀와. 멀리 가도 무전은 돼.
조심해서 가.
돌아올 연료는 꼭 챙겨.
{planet} 떠났구나. 어디로 가?
> 옆 행성 = 금방 다녀오겠네.
> 다른 별 = 멀리 가네. 난 여기 남아 있을게.
돌아오는 길도 잘 기억해 둬.
이제 너 보려면 하늘을 봐야겠다.
다녀와. 여기 일은 내가 하고 있을게.
잘 다녀와. 올 때 연료 조심하고.
#player.leaves.follow
이 항성계 안에 내리면 나도 따라갈 수 있어.
여길 떠나는구나. 가까운 행성이면 나도 갈 수 있어.
네가 어디 내리는지 알아야 나도 갈 수 있어.
멀리 가 있어도 동료 창은 열 수 있어.
따라가려면 연료부터 봐야겠네.
먼저 가 있어도 돼.
우주까진 못 따라가. 다른 행성에 내리면 그때 갈게.
내릴 행성을 정하면 나도 거기로 갈 수 있어.
#player.leaves.first
나가는구나. 돌아올 연료는 남겨 둬.
떠나는구나. 다녀와.
{planet} 밖으로 나갔구나.
우주에서 {planet} 보면 어떻게 보여?
> 작아 보여 = 걸어 다니면 한참인데.
> 아직 커 = 아직 가까운가 보네.
떠나는 거 여기서도 보였어.
어디부터 가 보려고?
> 가까운 행성 = 금방 다녀오겠네.
> 멀리 갈 거야 = 그럼 연료를 넉넉히 챙겨야지.
새 행성에 가면 무슨 광석이 있나부터 봐.
멀리 나가도 무전은 잘 들려.
#player.returns
벌써 왔네.
돌아왔구나.
잠깐 나갔다 왔구나.
밖은 어땠어?
> 조용했어 = 여긴 계속 시끄러웠어.
> 복잡했어 = 고생했네. 좀 쉬어.
돌아오는 길은 괜찮았어?
> 금방 왔어 = 잘됐네.
> 연료가 빠듯해 = 얼른 채워. 다음엔 넉넉히 들고 가.
왔구나. 숨 좀 돌려.
멀리 갈 줄 알았는데 금방 왔네.
돌아왔다니 반갑네.
#player.returns.long
한참 만이네. 잘 다녀왔어?
> 잘 다녀왔어 = 먼 길이었을 텐데 다행이네.
> 좀 힘들었어 = 고생했어. 이제 좀 쉬어.
여기 땅 밟는 것도 오랜만이겠다.
오래 나갔다 왔네. 어디가 제일 괜찮았어?
> 다른 행성 = 그래? 나도 한번 가 보고 싶네.
> 여기가 나아 = 그래. 있던 데가 편하지.
돌아왔네. 내 위치도 볼래?
> 표시해 줘 [mark] = 내가 있는 곳을 화면에 표시했어.
> 괜찮아 = 그래. 곧 보겠지.
왔구나. 오래 걸렸네.
오래 비웠네. 공장부터 한번 둘러봐.
한참 안 보여서 어디 눌러앉은 줄 알았어.
#player.arrives
{planet}에 공장을 지으면 뭐부터 놓을 거야?
> 발전기 = 그래. 전기가 먼저지.
> 채굴기 = 캐려면 전기도 필요할 텐데.
> 구경만 할래 = 그래. 둘러보다 와.
{planet}에 내렸네. 거긴 아직 건물이 하나도 없어.
{planet} 도착했구나. 한 바퀴 둘러봐.
{planet}에 내렸네. 무슨 광석이 있나 봐 둬.
{planet:은} 어때? 지을 만한 땅이 있어?
> 넓어 = 그럼 나중에 쓸 데가 있겠네.
> 별로 없어 = 그럼 광석만 캐 와야겠네.
#player.arrives.ocean
바다 행성이네. 발 디딜 땅이 별로 없겠다.
땅이 모자라면 토대로 바다를 메우면 돼.
바다 보러 간 거야?
> 바다 보러 왔어 = 실컷 보고 와.
> 자원 찾으러 왔어 = 물은 넉넉하겠네.
바다 행성이구나. 짓기 전에 넓은 땅부터 찾아 봐.
#player.arrives.lava
거긴 용암이 있구나. 뜨겁겠다.
용암이 있는 데는 지열 발전기를 놓을 수 있어.
거긴 용암 때문에 밤에도 밝겠네.
용암 근처에 지열 발전기 놓을 만해?
> 자리 있어 = 잘됐네. 연료 없이도 전기가 나와.
> 마땅치 않아 = 그럼 다른 발전기를 놔야겠네.
용암 행성이네. 보기만 해도 덥다.
#player.arrives.ice
얼음 행성이네. 춥겠다.
하얀 땅에 공장을 지으면 멀리서도 잘 보이겠다.
거긴 다 얼어붙어서 조용하겠네.
거긴 온통 하얗겠네.
얼음 행성이면 고체 메탄이 있을 수도 있어. 찾아 봐.
#player.arrives.desert
사막이네. 지을 땅은 넓겠다.
사막이구나. 물은 구하기 힘들겠네.
지평선까지 모래야?
> 모래뿐이야 = 그럼 지을 땅은 많겠네.
> 바위도 있어 = 벨트 놓을 때 좀 걸리적거리겠네.
사막은 평평해서 벨트 깔기 좋아.
사막이면 그늘도 없겠네.
#player.arrives.gas
가스 행성이네. 내릴 땅이 없을 텐데.
거긴 땅이 없어서 계속 떠 있어야 해.
가스 행성은 위에서 내려다보는 게 볼 만하지.
가스 행성에선 궤도 수집기로 수소를 모을 수 있어.
가스 행성 옆이구나. 연료 떨어지지 않게 조심해.
#player.arrives.green
{planet:은} 지을 땅이 좀 있네.
거긴 물이 있어서 공장 짓기 좋겠다.
거기 풍경은 좀 어때?
> 물가가 좋아 = 공장 짓기엔 아까운 데네.
> 나무가 많아 = 태울 나무는 넉넉하겠네.
{planet:은} 땅도 있고 물도 있어. 살 만하겠네.
초록색 땅은 볼 때마다 반갑네. 천천히 둘러봐.
#player.arrives.barren
거긴 볼 건 없어도 캘 건 있을 거야.
거긴 바람이 없겠네. 풍력은 못 쓰겠어.
거긴 아무것도 없어서 지을 땅은 넉넉하겠네.
거기에 공장을 지으려면 태양광이나 화력이 필요하겠네.
#player.star
{star}에 도착했구나.
다른 별로 넘어갔네. 무전은 그대로 들려.
{star}까지 갔구나. 꽤 멀리 갔네.
다른 별까지 갔네. 연료는 넉넉해?
> 넉넉해 = 그럼 돌아올 걱정은 없네.
> 좀 빠듯해 = 돌아오기 전에 꼭 채워.
별에서 별까지 가는 것도 일이네.
#player.warp
워프하네. 빠르다.
워프하니까 순식간에 사라지네.
워프하는구나. 부럽다. 조금.
워프면 금방 도착하겠네.
워프만 있으면 옆 별도 금방이지.
#power.cold
핵융합 발전소에 연료봉이 떨어졌어. {item}부터 만들게.
핵융합 발전소가 멈췄어. 연료봉에 쓸 {item:이} 모자라.
연료봉이 안 와서 핵융합 발전소가 섰어. {item} 공장부터 지을게.
핵융합 발전소가 연료봉을 기다려. {item} 공장을 먼저 지을게.
핵융합 발전소가 쉬고 있어. 연료봉 만들 {item:이} 먼저야.
핵융합 발전소를 다시 돌리려면 {item:이} 있어야 해.
#power.spare
전기는 지금 있는 기계까진 괜찮아. 더 늘리긴 빠듯해.
지금은 잘 돌아가는데, 기계를 더 지으면 전기가 모자라.
> 발전 늘려 줘 [power] = 알았어. 발전소 지을 자리부터 찾을게.
> 나중에 [later] = 응. 당분간 이 얘긴 안 할게.
전기가 딱 쓰는 만큼만 나와. 남는 게 없어.
> 네가 맡아 [power] = 응. 발전기를 더 지을게.
> 일단 놔둬 [later] = 알았어. 나중에 다시 얘기하자.
새로 지을 기계에 쓸 전기가 모자라네.
공장을 더 지으려면 전기부터 늘려야 해.
지금 공장 돌리고 나면 전기가 거의 안 남아.
#power.low
전기가 좀 모자라. 필요한 만큼의 {n}%야.
> 내가 볼게 [later] = 그래. 그럼 당분간 안 물을게.
> 발전 좀 늘려 [power] = 알았어. 발전기 더 놓을게.
전력이 모자라. 지금 필요한 양의 {n}%야.
전기가 달려. 필요한 만큼의 {n}%밖에 안 나와.
전력이 {n}%야. 지금 기계를 더 지으면 더 모자라.
전력이 {n}%면 발전기부터 더 지어야겠어.
전력이 {n}%야. 발전기가 더 필요해.
> 네가 맡아 [power] = 발전기 지을 데부터 찾을게.
> 일단 놔둬 [later] = 그래. 한동안은 안 물어볼게.
공장이 느리다 했더니 전기가 {n}%밖에 안 되네.
전력이 {n}%로 떨어졌어. 발전소 연료도 확인해 봐.
#power.out
전력이 {n}%야. 발전기부터 늘릴까?
> 내가 할게 [later] = 그래. 그럼 부탁할게.
> 늘려 줘 [power] = 응. 발전기부터 지을게.
전력이 {n}%야. 기계들이 제 속도를 못 내고 있어.
전기가 많이 모자라. 필요한 만큼의 {n}%야.
다른 것보다 전기가 급해. 지금 {n}%야.
> 나중에 [later] = 알았어. 당장은 더 안 물을게.
> 발전기 지어 줘 [power] = 응. 바로 지으러 갈게.
전력이 {n}%야. 큰 기계는 나중에 짓는 게 좋겠어.
전기가 {n}%밖에 안 나와. 공장이 많이 느려졌어.
발전기부터 늘려야겠어. 전력이 {n}%야.
이건 좀 심각한데. 전력이 {n}%야.
#power.build
전기가 모자라서 {what} 하나 지었어.
{what} 지었어. 그래도 아직 넉넉하진 않아.
방금 {what} 지었어. 전기가 조금 늘 거야.
{what} 더 지었어. 공장이 전기를 꽤 많이 쓰네.
{what} 하나 더 놨어. 전기 모자란 게 신경 쓰여서.
제일 큰 전력망에 전기가 모자라길래 {what} 놨어.
#power.back
전력은 좀 나아졌어.
전기가 아까보다 낫네.
이제 필요한 전기는 거의 다 나와.
전기가 다시 넉넉해졌어. 오래 가면 좋겠다.
전력은 이제 괜찮아졌어.
전기 걱정은 일단 안 해도 되겠다.
전기 때문에 느리던 기계들이 이제 제대로 돌겠네.
#fuel.low
나 에너지 얼마 안 남았어.
나 조금 지쳤어. 에너지가 떨어져 가.
내 에너지가 좀 낮아. 곧 채워야 해.
내 에너지가 5분의 1도 안 남았어.
나 충전 좀 해야겠어.
#fuel.out
내 에너지가 거의 바닥이야.
나 충전이 급해. 움직일 힘이 얼마 없어.
내 에너지가 3%도 안 남았어.
나 이제 거의 못 움직여. 충전부터 해야 해.
내 연료가 다 떨어졌어. 뭐라도 태워야겠어.
#fuel.ok
충전했어. 이제 좀 움직일 만해.
에너지 급한 건 해결했어.
충전됐어. 다시 움직일 수 있겠네.
이제 움직일 힘은 있어.
에너지 채웠어. 이제 기운이 좀 나네.
#player.energy
너 에너지 얼마 안 남았어.
네 메카 연료가 없네. 석탄이라도 넣어.
네 에너지가 10%도 안 남았어.
멀리 가기 전에 에너지부터 채워.
네 메카 에너지 확인해. 거의 바닥이야.
#player.hp
네 메카 내구도 확인해. 위험해.
일단 물러나. 메카가 많이 다쳤어.
지금은 버티지 말고 빠져.
네 메카 내구도가 많이 낮아.
안전한 데로 가서 수리부터 해.
#player.dead
어. 괜찮아?
> 복귀할게 = 응. 기다릴게.
> 좀 쉬고 올게 = 그래. 천천히 와.
쓰러졌네. 천천히 일어나.
메카가 부서졌네. 다시 일어날 때까지 기다릴게.
일단 숨 좀 돌려.
방금 건 좀 아팠겠다.
#player.respawn
일어났네. 다행이야.
다시 일어났네. 천천히 가도 돼.
복귀했구나. 무리하지 마.
살아났구나. 메카는 괜찮아?
> 괜찮아 = 다행이네.
> 손봐야 해 = 그럼 수리부터 하고 움직여.
돌아왔네. 이번엔 조심해.
#enemy.attack
적이 공격해 와. 나는 싸울 줄 몰라.
적이 오고 있어. 난 전투는 못 해.
적이 오네. 반가운 손님은 아니야.
적이 공격 중이야. 포탑은 괜찮아?
> 멀쩡해 = 그럼 다행이고.
> 부족해 = 더 지어야겠네. 난 싸움은 못 도와줘.
적이 왔어.
#enemy.hit
공격받아서 {what:이} 부서졌어.
{what:이} 파괴됐어. 포탑이 더 있어야겠어.
적한테 {what:을} 잃었어.
부서진 건 {what:이야}. 다시 지어야겠네.
#enemy.end
조용해졌네. 끝난 것 같아.
공격이 끝났나 봐. 많이 안 부서졌으면 좋겠다.
적이 물러갔어. 다행이네.
이제 조용하네. 부서진 데 없나 한번 봐.
공격은 끝났어. 하던 일 계속하자.
#vein.low
{item} 광맥을 거의 다 캤어.
{item} 광맥이 얼마 안 남았어. 새 광맥을 찾아야 해.
{item} 광맥 하나가 곧 바닥날 거야.
{item} 캐는 데가 곧 비겠어. 다른 데도 봐 둬.
{item} 광맥이 거의 비었어. 옮길 준비를 해야겠네.
#vein.out
{item} 광맥이 바닥났어. 다른 데를 찾아야 해.
{item} 캐던 광맥 하나가 다 떨어졌어.
{item} 광맥 하나 다 캤어.
여기 {item:은} 다 캤어. 채굴기는 옮겨도 돼.
#error
하던 일이 꼬였어. 다시 해 볼게.
방금 하던 건 내가 실수했어. 다시 할게.
문제가 생겨서 잠깐 기다렸다 다시 해 볼게.
하던 일이 잘못돼서 잠깐 멈췄어. 조금 있다 다시 해 볼게.
문제가 좀 있었어. 조금 쉬었다 다시 할게.
#error.stop
계속하면 더 꼬일 것 같아. 일은 멈춰 둘게.
일이 안 돼서 여기서 멈췄어.
내 쪽에서 문제가 생겨서 일을 멈췄어.
일이 계속 안 되네. 일단 멈췄어.
> 다시 일해 [work] = 그래. 다시 해 볼게.
> 다른 일 하자 [goal] = 다른 목표를 골라 줘.
여러 번 해 봤는데 안 돼. 일을 바꿀까?
> 목표 바꾸자 [goal] = 새 목표를 여기서 골라 줘.
> 그대로 쉬어 [rest] = 알았어. 쉬고 있을게.
#stalled
하던 일이 한참 진전이 없어. 뭔가 막힌 것 같아.
일이 계속 그대로야. 다른 방법을 찾아야 할지도 몰라.
일이 안 풀려. 다른 일부터 할까?
> 일 바꾸자 [goal] = 새 목표를 골라 줘.
> 잠깐 쉬어 [rest] = 알았어. 잠깐 쉴게.
> 계속해 [work] = 알았어. 조금 더 해 볼게.
일이 한참 제자리네. 이런 날도 있지.
하던 일이 막혔어. 조금 더 기다려 볼게.
#tech
{tech} 연구 끝났어.
{tech} 연구 끝났어. 다음은 뭐 할까?
> 직접 고를게 [tech] = 연구 화면을 열었어.
> 네가 정해 [pick] = 알았어. 다음 연구는 내가 고를게.
> 나중에 [later] = 그래. 나중에 골라도 돼.
{tech} 연구 끝. 남은 연구가 하나 줄었네.
방금 {tech} 연구가 끝났어.
{tech} 다 됐어. 다음 연구는 네가 골라도 돼.
{tech} 연구 됐네. 이제 써먹기만 하면 돼.
#tech.1001
전자기학 끝났어. 이제 시작이야.
이제 풍력 발전기랑 채굴기를 지을 수 있어.
채굴기가 생겼으니 손으로 캘 일이 줄겠네.
이제 전기를 쓸 수 있어. 좀 공장다워지겠네.
광맥 위에 채굴기를 놓고 전기만 이으면 알아서 캐.
#tech.1002
이제 파란색 큐브를 만들 수 있어. 연구소에서 만들면 돼.
이제부터는 큐브를 넣어서 연구해야 해.
파란색 큐브는 자기 코일이랑 회로 기판으로 만들어.
전자기 매트릭스 연구 끝났어. 연구소부터 하나 짓자.
큐브만 잘 나오면 연구는 알아서 굴러가.
#tech.1101
이제 무선으로 메카를 충전할 수 있어.
자주 가는 데에 무선 동력 타워를 세워 두면 편해.
플라즈마 제어 연구 끝났어. 무선 동력 타워를 쓸 수 있어.
무선 동력 타워 옆에 서 있으면 메카가 충전돼.
무선 동력 타워는 메카를 충전할 때 전기를 꽤 먹어.
#tech.1102
이제 원유가 필요해. 나오는 데를 찾아봐야겠네.
이제 원유를 뽑아서 정제할 수 있어.
원유를 정제하면 정제유랑 수소가 같이 나와.
원유 정제소는 수소가 꽉 차면 멈춰. 뺄 데도 있어야 해.
원유는 나오는 자리에만 원유 추출기를 놓을 수 있어.
#tech.1103
이제 정제유로 수소를 더 만들 수 있어.
정제유를 분해하려면 수소도 조금 넣어 줘야 해.
정제유가 남으면 수소로 바꿔 쓰면 돼.
정제유를 분해하면 흑연도 같이 나와.
#tech.1104
정제유를 늘릴 방법이 생겼어.
석탄을 넣으면 정제유를 더 뽑을 수 있어.
수소가 남으면 정제유 만드는 데 써도 돼.
정제유가 모자라면 석탄이랑 수소로 늘리면 돼.
#tech.1111
이제 빨간색 큐브도 만들 수 있어.
에너지 매트릭스 연구 끝났어. 수소가 많이 들 거야.
빨간색 큐브는 흑연이랑 수소로 만들어.
빨간색 큐브 때문에 수소가 많이 필요해. 원유부터 찾자.
#tech.1120
이제 물을 퍼 올릴 수 있어. 물가에 펌프를 놓으면 돼.
이제 저장 탱크랑 펌프를 지을 수 있어.
물이랑 원유를 담아 둘 탱크가 생겼네.
수소나 정제유가 남으면 탱크에 모아 두면 돼.
#tech.1121
기초 화학 연구 끝났어. 이제부터 좀 복잡해져.
이제 플라스틱이랑 황산을 만들 수 있어.
플라스틱은 정제유랑 흑연으로 만들어.
황산을 만들려면 물이랑 돌도 필요해.
#tech.1122
이제 유기 결정을 만들 수 있어.
유기 결정에는 플라스틱이 들어가.
유기 결정은 노란색 큐브를 만드는 데 필요해.
유기 결정을 만들려면 물도 있어야 해.
#tech.1123
이제 티타늄 결정을 만들 수 있어.
티타늄 결정 하나에 티타늄 주괴가 세 개 들어.
티타늄 결정 연구 끝났어. 노란색 큐브가 가까워졌네.
노란색 큐브에 들어갈 재료가 하나 풀렸어.
#tech.1124
이제 노란색 큐브도 연구소에서 만들 수 있어.
노란색 큐브는 다이아몬드랑 티타늄 결정으로 만들어.
구조 매트릭스 연구 끝났어. 티타늄이 많이 들 거야.
노란색 큐브부터는 티타늄이 꼭 있어야 해.
#tech.1125
카시미르 결정 연구 끝났어. 재료가 만만치 않아.
이제 카시미르 결정을 만들 수 있어.
카시미르 결정에는 수소가 많이 들어.
카시미르 결정에는 그래핀도 들어가.
카시미르 결정은 차원 필터에 들어가.
#tech.1126
티타늄 유리 연구 끝났어. 잘 안 깨지겠네.
이제 티타늄 유리를 만들 수 있어.
유리 종류가 하나 더 늘었네. 이번 건 티타늄이 들어가.
티타늄 유리를 만들려면 물도 있어야 해.
티타늄 유리는 나중에 차원 필터에 들어가.
#tech.1131
이제 그래핀을 만들 수 있어.
그래핀은 흑연이랑 황산으로 만들어.
그래핀 때문에 흑연이 더 많이 들겠네.
솔라세일을 만들려면 그래핀이 있어야 해.
그래핀 연구 끝났어. 쓸 데가 꽤 많아.
#tech.1132
탄소 나노튜브 연구 끝났어.
이제 탄소 나노튜브를 만들 수 있어. 프레임 재료에 들어가.
탄소 나노튜브에는 그래핀이 들어가.
탄소 나노튜브를 만들려면 티타늄도 조금 필요해.
#tech.1134
이제 수소에서 중수소를 걸러 낼 수 있어.
분별기에 수소를 계속 흘리면 중수소가 조금씩 나와.
분별기는 벨트가 빠를수록 중수소가 많이 나와.
중수소는 핵융합 발전소에 넣을 연료봉에 들어가.
#tech.1142
입자 충돌기를 돌리려면 발전소부터 늘려야겠네.
입자 충돌기는 커서 자리를 넓게 잡아야 해.
입자 충돌기 연구 끝났어. 전기를 엄청 먹는 기계야.
입자 충돌기로도 중수소를 만들 수 있어.
이제 입자 충돌기를 지을 수 있어.
#tech.1143
기묘체 연구가 끝났어.
기묘체가 있으면 중력 렌즈를 만들 수 있어.
기묘체에는 입자 용기가 들어가.
기묘체를 만들려면 중수소도 모아야 해.
기묘체는 입자 충돌기에서 만들어.
#tech.1144
인공 태양 연구 끝났어. 이름부터 거창하네.
이제 인공 태양을 지을 수 있어.
인공 태양은 밤에도 안 꺼져.
인공 태양은 연료 만드는 게 제일 일이야.
인공 태양에는 반물질 연료봉을 넣어.
#tech.1151
이제 재료에 가속제를 뿌릴 수 있어.
가속제는 벨트에 스프레이 분사기를 놓아서 뿌려.
가속제를 뿌리면 기계가 전기를 더 먹어. 전력도 봐.
가속제를 뿌리면 더 빨리 만들거나 더 많이 만들 수 있어.
#tech.1152
가속제 MK.II 연구 끝났어. 효과가 더 좋아.
이제 가속제 MK.II를 만들 수 있어.
가속제 MK.II에는 다이아몬드가 들어가.
가속제 MK.I은 버리지 마. MK.II 만들 때 들어가.
가속제 MK.II에 다이아몬드를 갈아 넣을 줄은 몰랐네.
#tech.1153
가속제 MK.III 연구 끝났어. 제일 좋은 거야.
가속제 MK.III는 만드는 단계가 길어. 미리 준비해.
가속제는 이게 마지막 단계야.
이제 가속제 MK.III를 뿌릴 수 있어.
가속제 MK.III에는 탄소 나노튜브가 들어가.
#tech.1201
이제 조립기로 부품 공장을 지을 수 있어.
이제 조립기를 쓸 수 있어. 손이 좀 편해지겠네.
손으로 만들던 건 이제 조립기한테 맡기자.
조립기에는 재료를 넣어 줄 분류기도 달아야 해.
기어 같은 건 이제 손으로 안 만들어도 돼.
#tech.1202
조립기 MK.II 연구 끝났어. 바꿀 게 많겠네.
이제 더 빠른 조립기를 지을 수 있어.
조립기가 빨라지면 재료도 더 빨리 들어가.
조립기를 MK.II로 바꾸면 같은 자리에서 더 많이 나와.
#tech.1203
조립기 MK.III 연구 끝났어. 빠르긴 한데 비싸.
조립기 MK.III에는 양자 칩이 들어가. 아껴 써.
조립기가 빨라도 재료가 안 오면 소용없어.
조립기 MK.III는 전기도 더 먹어.
#tech.1302
이제 프로세서를 만들 수 있어. 앞으로 계속 쓰게 될 거야.
프로세서 연구 끝났어.
프로세서는 회로 기판이랑 미정질 부품으로 만들어.
보라색 큐브를 만들려면 프로세서가 필요해.
#tech.1303
양자 칩 연구 끝났어. 이건 아껴 써야 해.
이제 양자 칩을 만들 수 있어.
양자 칩에는 프로세서가 들어가.
초록색 큐브를 만들려면 양자 칩이 있어야 해.
양자 칩은 재료 모으는 데 손이 많이 가. 미리 모아 두자.
#tech.1304
고급 채굴기가 생겼으니 광산을 다시 손봐도 되겠어.
이제 고급 채굴기를 지을 수 있어. 한 번에 넓게 캐.
고급 채굴기는 벨트 없이 화물 드론이 실어 가.
고급 채굴기는 전기를 많이 먹어.
#tech.1311
미정질 부품 연구 끝났어. 규소가 필요해.
이제 프로세서에 들어갈 미정질 부품을 만들 수 있어.
미정질 부품은 규소랑 구리로 만들어.
규소부터 모아 둬야겠어. 쓸 데가 많아질 거야.
#tech.1312
이제 보라색 큐브 차례야. 프로세서가 많이 들어.
정보 매트릭스 연구 끝났어. 슬슬 복잡해지네.
보라색 큐브에는 입자 광대역도 들어가.
보라색 큐브도 연구소에서 만들 수 있어.
#tech.1401
광석 녹이는 건 이제 제련기가 해.
철이랑 구리는 제련기를 따로 두는 게 편해.
자동 야금술 연구 끝났어. 이제 손으로 안 녹여도 돼.
제련기는 광산 가까이에 두면 벨트가 덜 들어.
#tech.1402
이제 흑연이랑 고순도 규소를 만들 수 있어.
석탄을 구우면 흑연이 돼. 빨간색 큐브에 필요해.
제련할 게 두 가지 늘었네. 제련기가 더 필요하겠어.
흑연은 연료로 태우기에도 좋아.
고순도 규소는 쓸 데가 많아. 넉넉히 만들어.
녹일 게 늘었으니 제련기도 더 지어야겠네.
#tech.1403
이제 다이아몬드를 만들 수 있어.
흑연을 제련기에 넣으면 다이아몬드가 나와.
제련기에서 보석이 나오는 건 좀 신기하네.
다이아몬드는 노란색 큐브에 들어가. 미리 만들어 두자.
흑연이 남으면 다이아몬드로 바꿔 두면 돼.
#tech.1411
이제 강철을 만들 수 있어.
강철이 필요하면 나한테 맡겨도 돼.
> 목표를 볼게 [goal] = 여기서 강철을 고르면 돼.
> 아직 괜찮아 = 그래. 필요할 때 말해.
공장 짓는 데 강철 들어갈 일이 많아.
철 주괴 세 개를 녹이면 강철 하나가 나와.
강철 때문에 철 주괴가 더 빨리 없어지겠네.
#tech.1412
화력 발전 연구 끝났어. 이제 바람만 믿지 않아도 돼.
화력 발전기는 연료가 끊기면 멈춰. 계속 넣어 줘야 해.
이제 석탄을 태워서 전기를 만들 수 있어.
석탄 광산 옆에 발전소를 지으면 편하겠네.
화력 발전기에는 흑연이나 수소를 넣어도 돼.
#tech.1413
티타늄 제련 연구 끝났어. 이 행성에도 광맥이 있으면 좋을 텐데.
이제 티타늄 주괴를 만들 수 있어. 쓸 데가 아주 많아.
티타늄 광석만 구해 오면 제련기로 녹일 수 있어.
티타늄은 다른 행성까지 가서 캐 와야 할 수도 있어.
티타늄은 결정 만드는 데도 들어가.
티타늄 광석은 두 개를 녹여야 주괴 하나가 나와.
#tech.1414
이제 티타늄 합금을 만들 수 있어.
티타늄 합금에는 황산이 들어가. 미리 만들어 둬.
티타늄 합금을 만들려면 강철도 필요해.
티타늄 합금은 티타늄이랑 강철, 황산으로 만들어.
성간 화물 정거장을 지으려면 티타늄 합금이 있어야 해.
#tech.1415
이제 토대로 바다를 메울 수 있어.
이제 땅이 모자라면 만들어 쓰면 되네.
토대를 깔면 울퉁불퉁한 땅도 평평해져.
토대 연구 끝났어. 이제 바다 위에도 지을 수 있어.
토대를 깔 때는 토사가 들어. 남은 양을 보고 써.
#tech.1416
핵융합 발전 연구 끝났어. 전력 걱정이 좀 줄겠다.
핵융합 발전소에는 중수소 연료봉을 넣으면 돼.
중수소 연료봉에는 티타늄 합금이랑 초자기장 고리가 들어가.
이제 핵융합 발전소를 지을 수 있어.
#tech.1417
차원 제련 연구 끝났어. 제련기보다 두 배 빨라.
이제 차원 제련기를 지을 수 있어.
제련기가 빨라지면 벨트도 더 빨라야 해.
차원 제련기로 바꾸면 같은 자리에서 두 배로 녹여.
#tech.1501
이제 햇빛으로 전기를 만들 수 있어.
바람이 없는 행성에서는 태양 전지가 낫겠네.
태양 전지는 해가 떠 있을 때만 전기가 나와.
태양 전지 패널을 지을 수 있어. 밤에는 쉬지만.
#tech.1502
광자 결합기 연구 끝났어.
광자 결합기는 솔라세일이랑 광선 수신기에 들어가.
광자 결합기까지 됐으니 솔라세일이 가까워졌네.
광자 결합기에는 프리즘이 들어가. 유리도 늘려야겠네.
광자 결합기를 만들려면 회로 기판도 필요해.
이제 광자 결합기를 만들 수 있어.
#tech.1503
솔라세일 연구 끝났어. 우주에 거울을 띄우는 거야.
이제 별 둘레에 솔라세일을 띄울 수 있어.
솔라세일을 쏘려면 스피어 화면에서 궤도부터 만들어야 해.
솔라세일은 전자기 레일 이젝터로 쏴.
솔라세일을 계속 쏘려면 그래핀이 많이 들어.
#tech.1504
이제 광선 수신기를 지을 수 있어.
광선 수신기는 별이 오래 보이는 데 놓는 게 좋아.
이제 스피어에서 만든 전기를 땅에서 받을 수 있어.
광선 수신기 연구 끝났어. 궤도에서 전기를 받는 거야.
솔라세일이 만든 전기도 광선 수신기로 받으면 돼.
광선 수신기 연구 끝났어. 하늘에서 전기가 오는 거네.
#tech.1506
반물질 연구 끝났어. 여기까지 왔네.
이제 반물질을 만들 수 있어.
반물질은 임계 광자로 만들어. 광선 수신기에서 나와.
임계 광자를 입자 충돌기에 넣으면 반물질이 나와.
하얀색 큐브를 만들려면 반물질이 필요해.
#tech.1507
하얀색 큐브에는 다른 색 큐브가 다 들어가.
우주 매트릭스 연구 끝났어. 이게 마지막 색이야.
큐브 색을 다 섞으니까 하얀색이 되네.
하얀색 큐브에는 반물질도 들어가.
하얀색 큐브를 만들려면 재료가 여섯 가지나 필요해.
이제 하얀색 큐브를 만들 수 있어.
#tech.1508
임무는 끝났어. 이제부터는 하고 싶은 거 하자.
임무는 끝났어. 공장은 더 지어도 돼.
임무 완료야. 다음에 뭘 할지는 우리가 정하면 돼.
임무 완료래. 여기까지 오느라 고생했어.
임무는 다 끝났다는데, 이제 뭐 할래?
> 나 따라와 [follow] = 그래. 뒤에서 따라갈게.
> 공장 더 짓자 [goal] = 그래. 뭘 지을지 골라 줘.
> 쉬자 [rest] = 그래. 좀 쉬자.
#tech.1511
이제 전기를 모아 둘 수 있어.
축전지 연구 끝났어. 남는 전기는 여기 담으면 돼.
전기가 남을 때 축전지에 모아 두면 모자랄 때 써.
축전지는 전력망에 붙이기만 하면 알아서 충전돼.
축전지 연구 끝났어. 비상용 전기가 생긴 셈이네.
#tech.1512
이제 전기도 축전지에 담아서 실어 나를 수 있어.
다 쓴 축전지는 다시 실어 와서 충전해야 해.
이제 에너지 교환기를 지을 수 있어.
충전한 축전지를 화물선으로 보내면 다른 행성도 전기를 써.
에너지 교환기는 충전할지 방전할지 골라서 써.
#tech.1513
지열 발전 연구 끝났어. 용암도 쓸 데가 있네.
지열 발전기는 용암이 있는 곳에 지을 수 있어.
지열 발전기는 연료가 필요 없어.
이제 지열 발전기를 지을 수 있어.
용암이 있는 행성이면 지열로 전기를 만들 수 있어.
용암이 있는 행성에 지열 발전기를 지어 보자.
#tech.1521
이제 스피어에 들어갈 부품을 만들 수 있어.
다이슨 스피어 부품 연구 끝났어. 진짜 짓는 거네.
스피어 부품에는 프레임 재료, 솔라세일, 프로세서가 들어가.
프레임 재료를 만들려면 탄소 나노튜브가 필요해.
다이슨 스피어 부품은 로켓을 만드는 데 들어가.
#tech.1522
스피어 뼈대는 로켓을 쏴서 지어.
이제 로켓을 쏠 수 있어. 여기까지 왔네.
수직 발사대 연구 끝났어. 쏠 때 꽤 시끄럽겠네.
수직 발사대에는 로켓을 계속 넣어 줘야 해.
이제 소형 운반 로켓을 만들 수 있어. 이름만 소형이야.
#tech.1523
스피어를 지을 수 있는 데가 늘었으니 설계를 키워도 되겠네.
이제 스피어를 더 넓게 지을 수 있어.
이제 적도에서 더 먼 데까지 스피어를 지을 수 있어.
스피어를 지을 수 있는 위도가 더 넓어졌어.
스피어를 별 위아래로 더 뻗을 수 있게 됐어.
#tech.1601
이제 벨트를 깔 수 있어. 좀 공장 같아지겠다.
물건 나르는 건 이제 벨트에 맡기면 돼.
벨트를 이으면 광석이 제련기까지 알아서 가.
벨트랑 분류기는 방향이 있어. 거꾸로 놓지 않게 봐.
벨트랑 분류기 연구 끝났어. 들고 나를 일이 줄겠네.
#tech.1602
분배기를 쓰면 벨트 하나를 여러 개로 나눌 수 있어.
이제 벨트에 갈림길을 만들 수 있어.
이제 분배기를 지을 수 있어.
분배기로 벨트 두 개를 하나로 합칠 수도 있어.
분배기는 어느 쪽으로 먼저 보낼지 정할 수 있어.
#tech.1603
물건이 밀리는 벨트는 고속 벨트로 바꾸면 돼.
이제 고속 컨베이어 벨트를 깔 수 있어.
광석 벨트부터 고속으로 바꾸는 게 좋겠어.
벨트만 빨라도 소용없어. 기계가 느리면 그대로 쌓여.
고속 벨트는 기본 벨트보다 두 배 빨라.
#tech.1604
행성 운송 시스템 연구 끝났어. 벨트로 다 안 이어도 돼.
이제 화물 드론을 쓸 수 있어. 물건이 날아다니겠네.
물류탑은 자리를 꽤 차지해. 넓은 데를 봐 둬.
물류탑끼리는 벨트 없이도 물건을 주고받아.
화물 드론은 전기로 날아. 물류탑에 전기를 넉넉히 줘.
이제 행성 안에서 쓰는 물류탑을 지을 수 있어.
#tech.1605
이제 다른 행성에서도 물건을 받을 수 있어.
모자란 광석은 다른 행성에서 실어 오면 돼.
성간 운송 시스템 연구 끝났어. 다른 행성 것도 가져올 수 있어.
이제 화물선을 띄울 수 있어. 행성 하나로는 부족했지.
성간 화물 정거장에는 화물선을 넣어 줘야 해.
성간 운송 시스템 연구 끝났어. 이제 공장이 더 커지겠네.
#tech.1606
이제 가스 행성에서도 자원을 모을 수 있어.
궤도 수집기를 띄워 두면 알아서 수소를 모아.
궤도 수집기가 모은 건 화물선이 가서 실어 와.
궤도 수집기 연구 끝났어. 수소 걱정은 좀 덜겠네.
궤도 수집기는 가스 행성의 적도에만 띄울 수 있어.
#tech.1607
이제 벨트에 물건을 겹쳐서 실을 수 있어.
벨트 하나에 더 많이 실을 방법이 생겼어.
물건을 겹쳐 실으면 벨트를 덜 깔아도 돼.
자동 중첩기 연구 끝났어. 물건을 쌓아서 보내는 기계야.
벨트가 꽉 차는 데에 자동 중첩기를 달면 좋아.
#tech.1608
가까운 데는 물류 봇이 날라 줘.
이제 물류 봇이 네 가방까지 배달해 줘.
물류 센터는 상자 위에 올려서 써.
자주 쓰는 건물을 가방에 자동으로 채울 수 있어.
물건이 적으면 물류탑 없이 물류 봇으로도 충분해.
물류 봇 연구 끝났어. 심부름꾼이 생긴 셈이네.
#tech.1702
이제 전자기 터빈을 만들 수 있어.
전자기 터빈 연구 끝났어. 손이 많이 가는 부품이야.
전자기 터빈에는 전기 모터가 들어가.
전자기 터빈을 만들려면 자기 코일도 필요해.
전자기 터빈은 나중에 초자기장 고리에 들어가.
#tech.1704
우주 워퍼는 돌아올 때 쓸 것도 남겨 둬.
우주 워퍼 연구 끝났어. 이제 다른 별도 갈 만하겠네.
이제 우주 워퍼를 만들 수 있어.
화물선도 우주 워퍼가 있어야 다른 별까지 빨리 가.
우주 워퍼는 중력 렌즈로 만들어.
#tech.1705
이제 초록색 큐브 차례야. 이건 좀 비싸.
초록색까지 왔네. 이제 하얀색 하나 남았어.
초록색 큐브에는 양자 칩이 들어가.
초록색 큐브를 만들려면 중력 렌즈도 필요해.
초록색 큐브 하나면 우주 워퍼가 여덟 개 나와.
#tech.1711
초자기장 고리 연구 끝났어. 이름이 거창하네.
초자기장 고리에는 자석이 들어가.
이제 초자기장 고리를 만들 수 있어.
초자기장 고리에는 전자기 터빈이 들어가.
중수소 연료봉을 만들려면 초자기장 고리가 필요해.
#tech.1712
위성 변전소는 전기가 닿는 범위가 아주 넓어.
위성 변전소로 바꾸면 테슬라 타워를 덜 세워도 돼.
위성 변전소 연구 끝났어. 타워 숲은 이제 그만.
위성 변전소는 공장 한가운데 두는 게 좋아.
이제 위성 변전소를 지을 수 있어.
#tech.1801
이제 포탑을 지을 수 있어. 안 쓰면 더 좋고.
방어는 이제 포탑한테 맡기자.
포탑은 사거리 안쪽만 지켜 줘. 자리를 잘 골라.
가우스 포탑에는 탄약을 넣어 줘야 해.
포탑 연구 끝났어. 공장 지킬 방법이 생겼네.
#tech.empty
연구 목록이 비었네.
> 목록 볼게 [tech] = 연구 화면 열었어. 골라 봐.
> 네가 골라 [pick] = 알았어. 다음 연구는 내가 고를게.
다음에 뭘 연구할까?
> 내가 고를게 [tech] = 응. 여기서 골라 줘.
> 네가 골라 봐 [pick] = 알았어. 지금 할 만한 걸로 고를게.
> 좀 이따 [later] = 그래. 당분간 안 물어볼게.
연구가 멈췄어. 다음 걸 정해 줘.
> 목록 열어 줘 [tech] = 여기서 차례대로 넣으면 돼.
> 맡길게 [pick] = 그럼 내가 고를게.
지금은 연구하는 게 없어.
다음 연구는 천천히 골라도 돼.
연구소가 놀고 있어. 뭘 연구할까?
> 연구 보자 [tech] = 여기서 골라 줘.
> 네가 정해 [pick] = 알았어. 내가 고를게.
> 아직은 놔둬 [later] = 그래. 당분간 연구 얘긴 안 할게.
연구할 게 없어서 연구소가 쉬고 있어.
#tech.changed
연구를 {tech:으로} 바꿨네. 알았어.
{tech}부터 하는구나. 그것도 괜찮아.
연구 순서 바꾼 거 봤어.
이번엔 {tech} 연구네.
{tech:이} 먼저면 필요한 큐브가 달라질 수도 있어.
#tech.wait
연구가 더디네. {item:이} 모자란가 봐.
연구소에 {item:이} 떨어졌어.
{item:이} 연구소까지 안 와. 어디서 막혔나 봐.
연구를 하려면 {item}부터 있어야 해.
{item} 만드는 공장은 잘 돌아가?
> 아직 안 지었어 = 그래서 모자랐구나.
> 목표로 잡자 [goal] = 만들 물건을 여기서 골라 줘.
> 잘 돌아가 = 그럼 연구소까지 오는 길이 막혔나 봐.
{item:이} 연구소까지 잘 가는지 한번 봐 줘.
{item} 남는 거 있으면 연구소에 직접 넣어 줘도 돼.
{item:이} 없어서 연구가 멈췄어. 좀 있어?
> 연구소에 넣을게 = 고마워. 그럼 다시 돌 거야.
> 기술을 볼게 [tech] = 연구 화면 열었어.
> 지금은 없어 [later] = 알았어. 그 얘기는 미뤄 둘게.
연구에 {item:이} 필요한데 내 가방에도 없어.
#cube.6001
첫 파란색 큐브가 나왔어.
전자기 매트릭스가 나왔어. 파란색 큐브 말이야.
파란색 큐브가 나오기 시작했어. 이제 연구할 수 있겠네.
파란색 큐브가 나왔으니 연구할 걸 골라 봐.
파란색 큐브 하나 나왔어. 시작은 했네.
#cube.6002
첫 빨간색 큐브가 나왔어.
빨간색 큐브도 나오니까 연구할 게 늘겠네.
빨간색 큐브에 수소가 들어갔다는데 티가 안 나네.
에너지 매트릭스가 나왔어. 빨간색 큐브 말이야.
빨간색 큐브까지 왔네. 다음은 노란색이야.
#cube.6003
첫 노란색 큐브가 나왔어. 꽤 왔네.
노란색 큐브에는 다이아몬드가 들었어. 비싼 거네.
노란색 큐브까지 왔네. 다음은 보라색이야.
노란색 큐브가 나왔어. 티타늄 구해 온 보람이 있네.
구조 매트릭스가 나왔어. 노란색 큐브 말이야.
#cube.6004
첫 보라색 큐브가 나왔어. 슬슬 복잡해지지.
정보 매트릭스가 나왔어. 보라색 큐브 말이야.
보라색 큐브는 하나 만드는 데 부품이 꽤 들어가.
보라색 큐브까지 왔네. 이제 두 색 남았어.
정보 매트릭스가 하나 나왔어. 프로세서가 많이 들었지.
보라색 큐브가 나오기 시작했어. 프로세서 아껴 써야겠다.
#cube.6005
첫 초록색 큐브네. 비싼 거니까 아껴 써.
중력 매트릭스가 나왔어. 초록색 큐브 말이야.
초록색 큐브로는 우주 워퍼도 만들 수 있어.
초록색 큐브까지 왔네. 이제 하얀색만 남았어.
초록색 큐브가 나오기 시작했어. 여기까지 꽤 걸렸네.
#cube.6006
하얀색 큐브가 나왔어. 여기까지 볼 줄은 몰랐네.
드디어 하얀색 큐브네.
하얀색 큐브 하나에 다섯 색이 다 들어 있어.
첫 하얀색 큐브야. 이게 마지막 색이야.
우주 매트릭스가 나왔어. 하얀색 큐브 말이야.
#first.power
{item} 하나 섰네. 공장은 전기부터지.
첫 {item:이네}. 이제 시작이네.
첫 {item:이야}. 멀리서도 보여?
> 보여 = 응. 이제 여기가 시작점이네.
> 안 보여 = 더 많이 지으면 보이겠지.
{item:이} 생겼으니 곧 기계도 돌릴 수 있겠다.
{item} 놓은 거 봤어. 전기는 넉넉할수록 좋아.
#first.belt
첫 벨트가 깔렸네. 이제 좀 공장 같다.
이 벨트는 어디까지 이을 거야?
> 바로 옆까지 = 그럼 금방 끝나겠네.
> 저 멀리 = 벨트를 넉넉히 챙겨야겠네.
첫 벨트네. 이제 들고 나를 일이 줄겠다.
이제 물건이 벨트 타고 알아서 다니겠네.
벨트가 생겼으니 기계끼리 이어 보자.
#first.sorter
첫 분류기네. 작아서 못 볼 뻔했어.
첫 분류기야. 벨트에서 물건을 집어 기계에 넣어 줘.
분류기는 방향이 있어. 화살표를 잘 봐.
저 분류기로 뭘 옮길 거야?
> 원료 = 기계에 넣을 거구나.
> 부품 = 다음 기계로 보내는 거네.
분류기가 있으면 손으로 넣고 뺄 일이 없어.
#first.smelter
첫 제련기네. 이제 광석을 녹일 수 있어.
제련기가 생겼네. 뭐부터 녹일 거야?
> 철부터 = 그래. 철은 어디에나 들어가.
> 구리부터 = 코일이랑 기판에 쓰겠네.
> 다른 거야 = 뭐가 나올지 궁금하네.
제련기가 생겼으니 손으로 녹이는 건 그만해도 되겠다.
첫 제련기야. 전기랑 광석만 있으면 알아서 녹여.
#first.assembler
첫 {item:이네}. 이제 손으로 안 만들어도 되겠다.
조립기가 생겼네. 뭐부터 만들 거야?
> 부품부터 = 그래. 손이 좀 편해지겠네.
> 건물 = 공장이 공장을 짓는 셈이네.
이제 만드는 건 기계한테 맡기자.
{item:은} 재료가 끊기면 놀아. 벨트로 이어 줘.
첫 {item:이야}. 다 만든 걸 빼낼 분류기도 달아야 해.
#first.chem
첫 화학 정제소네. 덩치가 꽤 커.
이제 플라스틱 같은 걸 만들 수 있겠네.
화학 정제소 옆에는 저장 탱크가 있으면 편해.
화학 정제소엔 뭐부터 넣을 거야?
> 정제유 = 플라스틱을 만들려는구나.
> 물부터 = 그럼 펌프부터 놓아야겠네.
화학 정제소가 생겼어. 이제부터 재료가 좀 까다로워.
#first.lab
첫 연구소네. 이제 연구를 시작할 수 있어.
연구소가 생겼으니 큐브를 만들어야겠네.
첫 연구소네. 위로 더 쌓을 거야?
> 일단 한 층 = 그래. 나중에 더 쌓아도 돼.
> 끝까지 올릴래 = 그럼 멀리서도 보이겠네.
연구소는 연구도 하고 큐브도 만들어.
연구소는 밤에 보면 꽤 예뻐.
#first.station
첫 물류탑이네. 이제 드론이 물건을 날라 줄 거야.
물류탑이 생겼으니 긴 벨트는 안 깔아도 되겠네.
물류탑에 뭐부터 넣을 거야?
> 광석부터 = 제련기 근처로 보내면 되겠네.
> 부품부터 = 공장 여러 군데서 받아 쓰겠네.
물류탑은 하나로는 소용없어. 받을 쪽에도 지어야 해.
물류탑에 화물 드론 넣는 것도 잊지 마.
#first.turret
첫 포탑이네. 쓸 일 없으면 좋겠다.
포탑을 놨네. 이제 좀 든든하겠다.
여기부터 지킬 거야?
> 여기부터 = 그래. 하나씩 늘려 가면 되지.
> 일단 시험 중 = 어디까지 닿나 보는 거구나.
포탑이 있으면 적이 와도 시간은 벌겠네.
#first.storage
첫 {item:이네}. 가득 채우려면 한참 걸리겠어.
물건 넣어 둘 데가 생겼네. 같이 쓰자.
이제 가방 말고도 물건 둘 데가 있네.
{item}에 뭐 넣을지 정했어?
> 정했어 = 그럼 벨트만 이으면 되겠네.
> 남는 거 아무거나 = 그럼 금방 꽉 차겠네.
가방이 무거우면 {item}에 좀 덜어 놔.
#first.miner
첫 {item:이네}. 이제 손으로 안 캐도 돼.
이제 원료는 기계가 캐 주겠네.
{item:은} 전기가 있어야 돌아. 전선을 이어 줘.
{item:이} 생겼으니 벨트도 이어야겠네.
여기서 나온 건 바로 쓸 거야?
> 바로 써 = 그럼 바로 옆에 기계를 놓으면 되겠네.
> 모아 둘래 = 그럼 벨트 끝에 상자를 놔.
#first.launcher
첫 {item:이네}. 하늘 볼 일이 생겼어.
첫 {item:이} 섰네. 이제 쏠 것만 있으면 되겠네.
{item:은} 전기를 많이 먹어. 발전소도 늘려야겠네.
드디어 {item:이} 생겼네. 여기까지 왔구나.
{item} 다 지었네. 얼른 쏘는 거 보고 싶다.
#first.stellar
성간 화물 정거장이 생겼네. 이제 다른 행성이랑 이어지는 거야.
성간 화물 정거장으로 뭘 나를 거야?
> 광석이야 = 그럼 다른 행성 광맥도 쓸 수 있겠네.
> 필요할 때 정해 = 그래. 천천히 정해.
첫 성간 화물 정거장이네. 이제 다른 행성도 우리 창고야.
성간 화물 정거장은 전기를 많이 먹어. 넉넉히 대 줘.
성간 화물 정거장에는 화물선을 넣어야 다른 행성까지 가.
#first.ship
화물선이 있으면 다른 행성까지 물건을 보낼 수 있어.
첫 화물선이 나왔어.
화물선이 다 됐어. 뭐부터 실을래?
> 티타늄 = 멀리서 가져올 만하지.
> 규소 = 칩 만드는 데 쓰겠네.
> 아직 미정 = 그래. 배부터 있으면 됐지.
화물선은 드론보다 훨씬 멀리 가.
화물선은 성간 화물 정거장에 넣어 주면 돼.
#first.sail
솔라세일을 어느 궤도로 쏠지 정했어?
> 설계 보자 [sphere] = 궤도는 여기서 만들면 돼.
> 정해 뒀어 = 그럼 쏘기만 하면 되겠네.
첫 솔라세일이 나왔어. 별 둘레에 띄우는 거야.
솔라세일은 생각보다 얇네. 잘 날겠다.
솔라세일이 나왔으니 이젝터로 쏘기만 하면 돼.
솔라세일은 시간이 지나면 사라져. 계속 쏴 줘야 해.
#first.rocket
로켓이 나왔네. 발사대까지 벨트는 이었어?
> 이었어 = 그럼 곧 쏘겠네.
> 아직 안 이었어 = 그럼 벨트부터 이어야겠네.
첫 로켓이 나왔어. 이제 진짜 시작이네.
첫 로켓이 준비됐어. 이제 쏠 차례네.
소형 운반 로켓이야. 이름만 소형이지.
로켓을 쏘면 스피어 뼈대가 지어져.
드디어 로켓이네. 재료 모으느라 고생했어.
#first.ray
이제 스피어가 만든 전기를 받을 수 있어.
광선 수신기는 별이 보여야 전기를 받아.
광선 수신기로 나중에 임계 광자도 만들 수 있어.
첫 광선 수신기네. 하늘에서 전기가 오는 거야.
첫 광선 수신기네. 별에서 전기를 받는 거야.
광선 수신기가 생겼네. 하늘만 보고 있어도 일하는 거야.
#count
건물이 {n}개라니. 많이도 지었네.
건물이 {n}개면 하나 찾는 것도 일이겠네.
이 행성에 건물이 {n}개나 있어.
{planet} 건물이 {n}개나 되네.
벌써 건물 {n}개야. 처음엔 아무것도 없었는데.
#count.100
건물이 백 개까지 늘었네. 벨트까지 다 세서.
{planet}에 건물이 벌써 백 개나 있네.
건물이 벌써 100개야. 아직은 셀 만하네.
여기 건물 수가 세 자리가 됐네.
건물이 백 개 됐어.
건물 백 개네. 이제 시작이지.
#count.500
건물이 오백 개네. 이제 제법 공장 같아.
{planet} 건물이 오백 개를 넘었어.
건물이 오백 개라니. 난 하나씩은 못 세겠다.
건물이 오백 개야. 천 개까지 반 왔네.
이 행성에만 건물이 오백 개야. 꽤 빽빽하네.
#count.1000
이 행성에만 건물이 천 개야.
건물이 천 개쯤 되니까 길 찾기도 일이네.
건물이 1,000개네. 우주에서도 보이겠다.
하나씩 짓던 게 어느새 천 개가 됐네.
{planet} 건물이 천 개야. 땅이 넓긴 하네.
벌써 건물 천 개네. 언제 이만큼 지었지.
#count.2500
건물이 이천오백 개면 고칠 데 찾는 것도 일이겠어.
{planet}에 건물이 2,500개야.
건물이 2,500개라니. 재료도 엄청 들었겠네.
건물이 이천오백 개야. 빈 땅 찾기가 점점 어렵겠다.
건물 이천오백 개네. 천 개일 때가 엊그제 같은데.
#count.5000
건물이 5,000개야. 행성이 좀 무거워졌겠네.
{planet} 하나에 건물이 오천 개야.
건물이 오천 개면 한 번씩 보기만 해도 한참이야.
건물이 오천 개야. 맨 먼저 지은 거 기억나?
> 기억나 = 대단하네. 난 벌써 헷갈려.
> 잊어버렸어 = 오천 개나 되면 그럴 만하지.
건물 오천 개면 공장이 아니라 도시네.
#count.10000
이 행성에만 건물이 만 개야.
건물이 만 개쯤 되면 지도 없이는 길 잃겠네.
{planet}에 건물이 1만 개야. 벨트까지 다 세서.
건물이 만 개야. 세는 건 포기했어.
건물 만 개라니. 여기까지 지을 줄은 몰랐네.
#count.20000
건물이 이만 개야. 땅이 넓긴 하다.
건물이 이만 개면 하나쯤 잃어버려도 모르겠네.
건물이 2만 개야. 이제 땅보다 건물이 더 많이 보이네.
건물이 만 개쯤에서 멈출 줄 알았는데 이만 개네.
{planet} 건물이 이만 개야.
#rate
{item:이} 1분에 {n}개씩 나와. 이제 걱정은 덜었네.
{item} 생산이 1분에 {n}개를 넘었어.
{item} 생산이 분당 {n}개야. 괜찮네.
{item:이} 1분에 {n}개씩 나오네.
{item:이} 1분에 {n}개네. 처음 생각하면 많이 늘었어.
{item} 공장이 잘 돌아가네. 1분에 {n}개야.
#hours
여기서 {n}시간을 보냈네.
시계 보니까 벌써 {n}시간 지났네.
여기 온 지 {n}시간쯤 됐어.
벌써 {n}시간째네. 가끔은 좀 쉬어.
{n}시간이나 지났네. 물 한잔 마시고 와.
{n}시간 됐어. 시간 가는 줄 몰랐네.
#hours.1
시작한 지 벌써 한 시간이야.
한 시간 지났네. 시작치곤 괜찮아.
시작한 지 한 시간 됐네. 금방 갔어.
여기 온 지 한 시간 됐어. 아직 할 일이 많네.
#hours.3
세 시간 지났네. 금방이야.
벌써 세 시간이나 됐네.
처음 세 시간은 어떻게 갔는지도 모르겠네.
세 시간이면 영화 한 편 보고도 남네.
세 시간째네. 여기선 시계가 빠른 것 같아.
#hours.5
다섯 시간 됐어. 아직 할 일 많아?
> 좀 남았어 = 무리하지 마. 공장은 어디 안 가.
> 거의 끝났어 = 그럼 조금만 더 하자.
벌써 다섯 시간 지났어. 시간 참 빠르네.
다섯 시간쯤 되니까 이 행성도 좀 익숙하네.
하나만 더, 하나만 더 하다 보니 다섯 시간이네.
다섯 시간째야. 좀 쉬었다 할래?
> 쉬자 [rest] = 그래. 나도 쉴게.
> 더 할래 = 그래. 계속하자.
#hours.10
어느새 열 시간이 지났어.
벌써 열 시간이야. 뭐가 제일 기억나?
> 첫 공장 = 기계 몇 대 안 되던 때네.
> 첫 비행 = 우주는 처음 나갈 때가 제일 떨리지.
열 시간이면 하루의 거의 반이네.
열 시간째야. 눈 좀 쉬게 해 줘.
열 시간이면 큰 공장 하나는 짓고도 남지.
#hours.20
스무 시간 됐네. 네 시간만 더 하면 꼬박 하루야.
스무 시간 됐어. 처음으로 돌아가면 뭐부터 할 거야?
> 전기부터 = 그래. 전기는 늘 모자라니까.
> 땅부터 볼래 = 그래. 자리를 잘 잡아야 나중에 편하지.
시간 참 잘 가네. 벌써 스무 시간이야.
스무 시간쯤 되니까 여기가 우리 동네 같네.
스무 시간이네. 밥은 먹고 해.
#hours.30
서른 시간 됐어. 하루하고도 여섯 시간이네.
서른 시간쯤 되면 첫날 일이 좀 멀게 느껴지지.
벌써 서른 시간이야. 오래 했네.
30시간째야. 처음에 뭐 지었는지 기억나?
> 아직 기억해 = 기억력 좋네.
> 가물가물해 = 그럴 만해. 많이 바뀌었으니까.
서른 시간이네. 공장이 처음보다 훨씬 커졌어.
#hours.50
50시간이네. 오래도 했다.
쉰 시간 됐어. 꼬박 이틀하고 두 시간이네.
쉰 시간이네. 백 시간까지 반 왔어.
여기서 보낸 쉰 시간 중에 뭐가 제일 재밌었어?
> 공장 짓기 = 나도. 줄 맞춰 놓으면 기분 좋지.
> 돌아다니기 = 구경할 데가 많긴 하지.
벌써 50시간이야. 이제 눈 감고도 짓겠네.
#hours.100
백 시간이야. 숫자가 좀 낯서네.
백 시간이면 나흘하고도 네 시간이야. 대단하네.
백 시간이네. 어디가 제일 기억에 남아?
> 시작한 곳 = 거기서 다 시작했지.
> 여기저기 많아 = 백 시간이면 그럴 만하지.
백 시간쯤 되니까 여기가 고향 같네.
백 시간을 분으로 세면 육천 분이야. 많이도 했네.
#sphere.node
스피어 첫 노드가 생겼어.
첫 노드가 올라갔어. 여기서부터 뼈대를 이을 거야.
별 옆에 작은 점 보여? 스피어 첫 노드야.
스피어 노드 하나 올렸을 뿐인데 벌써 뿌듯하네.
로켓이 스피어 첫 노드를 지었어. 이제 진짜 시작이네.
#sphere.1
스피어가 1% 올라갔어. 하늘에 뭐가 조금 보이려나.
스피어가 1% 지어졌어. 갈 길이 머네.
스피어가 이제 1%야. 0은 벗어났네.
스피어가 이제 1%쯤 됐어. 갈 길이 머네.
스피어 1%야. 이걸 백 번 하면 돼.
#sphere.10
스피어가 10분의 1 지어졌어.
스피어 10%야. 이걸 아홉 번 더 하면 돼.
스피어가 드디어 두 자릿수야. 10%.
스피어 10%까지 지었어.
스피어 10%야. 이대로만 가면 되겠지.
#sphere.25
스피어 4분의 1 됐어. 슬슬 모양이 나네.
스피어 25%야. 이만큼 더 하면 반이네.
스피어가 25%야. 하늘 한번 올려다봐.
스피어 25%까지 지었어.
스피어가 4분의 1이야. 아직 빈 데가 훨씬 많네.
#sphere.50
스피어가 절반 됐어. 반은 남았다는 얘기지.
스피어 절반이야. 지금까지 한 만큼만 더 하면 돼.
스피어 절반 채웠어. 돌아보니 꽤 멀리 왔네.
스피어 50%야. 설계 한번 볼래?
> 열어 줘 [sphere] = 지은 데랑 빈 데가 여기 보여.
> 땅에서 볼래 = 그래. 별 쪽을 올려다보면 보여.
스피어가 반을 채웠어. 이제부턴 남은 게 더 적어.
#sphere.75
스피어는 이제 4분의 1 남았어.
스피어 75%야. 이제 남은 걸 세는 게 빠르겠네.
스피어 75%. 끝이 가까워졌어.
스피어가 75%야. 우주에서 보면 꽤 볼 만하겠다.
스피어 4분의 3이 됐어. 조금만 더 하자.
#sphere.90
스피어는 이제 10%만 더 지으면 돼.
스피어 90%야. 끝이 보인다.
스피어 90%야. 원래 마지막이 제일 길지.
스피어가 90%까지 왔네.
스피어 90%야. 이제 빈 데가 오히려 눈에 띄네.
#sphere.100
스피어를 설계대로 다 지었어.
스피어 100%야. 더 올라갈 숫자가 없네.
스피어를 마지막까지 다 채웠어.
스피어 완성이야. 수고했어.
스피어를 다 지었어. 이제 뭐 하지?
> 목표 정하자 [goal] = 다음 할 일을 골라 줘.
> 스피어 볼래 [sphere] = 이게 우리가 지은 거야.
> 쉬어 [rest] = 그래. 좀 쉴게.
#order.sphere
다이슨 스피어네. 오래 걸릴 거야. 시작할게.
스피어 완성할 때까지 할게. 알았어.
큰 공사네. 하나씩 차근차근 할게.
별을 통째로 감싸자는 거네. 알았어.
스피어는 내가 맡을게. 재료부터 모을게.
#order.factory
어떤 공장인지 확인했어. 시작할게.
공장은 내가 지을게.
{item} 공장이네. 지을 자리부터 볼게.
알았어. {item} 공장 지을 준비할게.
{item:이} 더 필요하구나. 공장부터 지을게.
#order.research
연구 목표 확인했어. 바로 시작할게.
{tech} 연구 말이지. 알겠어.
그 연구는 내가 맡을게.
앞에 필요한 연구부터 차례로 할게.
{tech:이구나}. 큐브부터 챙길게.
#order.supply
{item} {n}개. 알겠어.
{item} {n}개 구해 올게.
{item} {n}개 모아서 가져다줄게.
모으는 대로 너한테 가져갈게.
{item} 구하러 갈게.
#order.done.sphere
스피어 다 지었어. 다음은 뭐 할까?
> 다른 일 맡길게 [goal] = 새로 맡길 일을 여기서 골라 줘.
> 설계부터 볼래 [sphere] = 다 지은 모양을 여기서 봐.
스피어 목표 끝났어. 좀 쉴게.
부탁한 스피어 다 지었어.
스피어 공사는 여기까지야. 다 됐어.
스피어를 마지막 조각까지 다 채웠네.
설계했던 스피어가 그대로 다 올라갔어.
여기는 {me}. 스피어 공사 다 끝났어.
스피어 다 지었어. 어떻게 됐는지 볼래?
> 설계 열어 줘 [sphere] = 다 지은 스피어는 여기서 보여.
> 직접 볼래 = 그래. 별 쪽을 올려다보면 돼.
스피어 일 끝났어. 너한테 갈까?
> 잠깐 와 줘 [come] = 그래. 지금 갈게.
> 뒤따라와 [follow] = 그래. 이제 네 뒤를 따라갈게.
> 일 더 있어 [goal] = 그럼 다음 일을 여기서 골라 줘.
스피어 설계를 빈칸 없이 다 채웠어.
로켓이랑 솔라세일은 이제 그만 쏴도 돼.
#order.done.factory
공장 다 됐어. 직접 둘러봐도 돼.
부탁한 공장 다 지었어. 더 지을 거 있어?
> 다음 목표 보자 [goal] = 이번엔 뭘 만들지 여기서 골라 줘.
> 여기까지 = 그래. 그럼 여기까지 할게.
지어 달라던 건 다 지었어.
부탁한 공장 다 세워 놨어.
맡긴 공장 공사는 끝났어.
여기는 {me}. 공장 공사 끝났어.
그 공장은 다 지었어. 이제 다른 일 할까?
> 다음 일 보자 [goal] = 다음 목표를 여기서 골라 줘.
> 연구부터 보자 [tech] = 연구 목록 열었어. 골라 봐.
> 좀 쉬어 [rest] = 그래. 좀 쉬고 있을게.
공장 다 지었어. 남은 재료 볼래?
> 보여 줘 [trade] = 내 가방에 남은 거야. 필요하면 가져가.
> 이리 와 줘 [come] = 알았어. 가방 들고 갈게.
부탁한 공장, 마무리까지 다 했어.
맡긴 공장은 이제 다 섰어.
공장에 들어갈 기계는 다 놨어.
#order.done.research
연구 끝났어. 다음 거 있어?
> 목록 볼게 [tech] = 연구 목록 열었어. 골라 봐.
> 네가 정해 [pick] = 알았어. 다음 연구는 내가 고를게.
> 나중에 [later] = 응. 다음에 얘기하자.
맡긴 연구는 다 끝났어.
네가 말한 연구까지 다 했어.
맡긴 연구 다 됐어.
부탁한 연구 마쳤어. 이제 쓸 수 있어.
연구 목표 끝났어. 새로 뭐가 생겼나 봐 봐.
이 연구는 끝났어. 연구 화면 볼래?
> 열어 줘 [tech] = 끝난 연구도 여기서 보여.
> 다음 건 네가 해 [pick] = 그럼 다음 연구 하나 골라 볼게.
> 나중에 볼게 [later] = 그래. 당분간 연구 얘긴 안 할게.
기술 하나 끝났네. 다음엔 무슨 일 할까?
> 목표 보자 [goal] = 연구 말고 다른 일도 고를 수 있어.
> 잠깐 와 [come] = 그래. 네 옆으로 갈게.
목표로 잡은 연구까지 다 끝냈어.
연구 목표 다 했어. 필요한 기술은 이제 다 있어.
#order.done.supply
{item} {n}개 다 줬어. 확인해 봐.
{item:은} 이게 마지막이야. 더 필요한 거 있어?
> 다른 일 맡길게 [goal] = 그래. 여기서 골라 줘.
> 이걸로 됐어 = 그래. 필요하면 또 말해.
부탁한 만큼 다 줬어.
부탁한 물건 다 가져다줬어.
부탁한 {item:은} 전부 건넸어.
마지막 것까지 네 가방에 넣었어.
배달 끝났어. 가방 확인해 볼래?
> 서로 보자 [trade] = 네 가방이랑 내 가방이 같이 보여.
> 다 받았어 = 그럼 됐어.
물건 다 줬어. 이제 뭐 할까?
> 또 맡길게 [goal] = 모아 올 물건은 여기서 정하면 돼.
> 따라와 [follow] = 그래. 따라갈게.
> 잠깐 쉬어 [rest] = 그래. 좀 쉴게.
여기는 {me}. 배달 끝났어.
이번 배달은 끝이야. 또 필요하면 말해.
#order.pause
알겠어. 멈출게.
쉬고 있을게. 다시 시킬 땐 동료 창을 열면 돼.
> 다시 일해 [work] = 그래. 다시 일할게.
> 잠깐 이리 와 [come] = 네 옆에 잠깐 가 있을게.
하던 일 멈출게. 여기서 기다릴게.
잠깐 멈출게. 어디까지 했는지는 기억해 둘게.
여기까지 하고 좀 쉴게.
#order.resume
다시 일할게.
하던 데부터 이어서 할게.
쉬는 시간 끝이네.
어디까지 했더라. 아, 여기네.
다시 일할 시간이구나. 알겠어.
#idle
조용하네.
벨트 보고 있으면 시간 가는 줄 모르겠다.
가끔은 그냥 서서 공장 구경하는 것도 괜찮아.
가방 칸이 한 줄만 더 있으면 좋겠다.
뭐가 안 돌아서 가 보면 꼭 분류기 하나가 빠져 있더라.
벨트가 막히면 이유가 있어. 찾기가 힘들어서 그렇지.
공장 길마다 이름을 붙이면 찾기 쉬울 텐데.
스피어로 별 하나를 통째로 덮는다니, 생각하면 좀 이상해.
정리할 게 생각났어. 내 가방이야.
너는 계획 세우고 짓는 편이야?
> 먼저 그려 둬 = 꼼꼼하네. 난 자꾸 까먹어.
> 지으면서 정해 = 그것도 괜찮지. 고치면 되니까.
공장은 위에서 볼 때랑 걸어 다닐 때랑 느낌이 달라.
나무는 한 그루쯤 남겨 두면 좋겠다.
벨트가 나란히 있으면 나도 모르게 몇 줄인지 세어 보게 돼.
커피 생각나네. 마시진 못하지만.
내 이름 {me} 말이야. 꽤 마음에 들어.
행성 이름은 직접 바꿔 봤어?
> 응, 바꿨어 = 그럼 찾기 쉽겠네.
> 그대로 뒀어 = 하긴, 바꾸면 더 헷갈릴 수도 있지.
드론들은 저렇게 많은데도 제자리를 잘 찾아오더라.
오늘은 뭐부터 할 거야?
> 연구부터 [tech] = 연구 목록 열었어. 골라 봐.
> 공장부터 [goal] = 뭘 만들지 여기서 골라 줘.
> 같이 걷자 [follow] = 그래. 따라갈게.
물류탑에 이름 붙여 놨어?
> 붙였어 = 그럼 찾기 편하겠다.
> 안 붙였어 = 많아지면 헷갈릴 텐데.
생각 중이야. 별 내용은 없어.
내가 지은 공장에서 뭐가 빠지면 내가 다시 놓을게.
둘이 하니까 덜 심심하네.
난 지도를 봐도 길을 잘 잃어.
광석 이름은 다 외웠는데 행성 이름은 자꾸 헷갈려.
쉬는 건 좋은데 가방은 그대로 무겁네.
계속 땅만 봤더니 목이 뻐근하네.
벨트 옆을 걸으면 나도 모르게 벨트랑 속도를 맞추게 돼.
심심할 땐 벨트에 뭐가 지나가나 구경해.
여기서 제일 먼 건물까지 걸어가면 얼마나 걸릴까.
한두 개씩 남은 부품은 버리기도 뭐하고 애매해.
여기 있을까, 너 따라갈까?
> 따라와 [follow] = 그래. 따라갈게.
> 여기 있어 [rest] = 그래. 여기서 쉴게.
서로 남는 거 있나 가방 좀 볼까?
> 열어 봐 [trade] = 필요한 거 있으면 여기서 옮기면 돼.
> 그냥 둘래 = 그래. 나중에 봐도 돼.
지금은 좀 한가해.
물류탑 위에 한번 앉아 보고 싶다.
제련기는 밤에 보면 예뻐.
지금 시간 좀 있어. 맡길 일 있어?
> 일 고를게 [goal] = 그래. 여기서 골라 줘.
> 이리 와 [come] = 그래. 네 쪽으로 갈게.
> 조용히 있자 [quiet] = 그래. 말 좀 줄일게.
#idle.joke
태양 전지는 밤마다 쉬네. 부럽다.
분류기가 제일 성실해. 불평을 안 해.
저장고가 꽉 차면 뚜껑이 안 닫힐 줄 알았는데 닫히네.
테슬라 타워 밑에 서면 머리카락이 곤두설 것 같아.
공장장은 너야. 나는 공장장 옆에 있는 사람이고.
수소는 제일 가벼운데 가방 자리는 똑같이 차지하네.
가방 비우려고 상자를 만들었더니 가방이 더 찼어.
철 주괴든 나무든 가방에선 똑같이 한 칸이네.
벨트를 똑바로 깔려고 하면 꼭 거기 돌이 있더라.
상자를 정리하다 보면 상자가 하나 더 필요해지더라.
드론들이 물류탑으로 몰려오면 꼭 퇴근길 같아.
석탄은 그렇게 오래됐는데 유통 기한이 없네.
출근도 공장, 퇴근도 공장이네.
설계도는 네모반듯했는데 행성이 둥글더라고.
손으로 안 만들려고 조립기를 손으로 만들었어.
솔라세일은 종잇장 같은데 전기를 만드네.
철 광산 1호, 철 광산 2호. 이름 짓기 참 쉽지.
분류기는 팔이 하나라 박수는 못 치겠네.
메카에도 의자가 있으면 좋겠다. 계속 서 있네.
연구소를 저렇게 높이 쌓으면 맨 위층은 경치가 좋겠다.
연구소를 위로 쌓는 건 땅값이 비싸서일 거야.
제련기 옆은 따뜻해. 겨울엔 인기 많겠다.
드론한테 이름 지어 줄까 했는데, 너무 많아.
벨트 아끼겠다고 직접 나르면 시간이 더 들더라.
내가 무선 동력 타워를 세우면 타워가 나를 충전해 줘. 공평하지.
#idle.day
낮이라 그런지 멀리까지 잘 보이네.
오늘 햇빛 괜찮네. 태양 전지가 좋아하겠다.
밝으니까 공장 지을 자리 찾기 좋네.
여긴 아직 낮이네. 공장 돌아보기 좋겠다.
낮에도 별은 보여. 해도 별이니까.
해가 높이 떴네. 일하기 좋겠다.
낮엔 공장이 구석구석 잘 보여서 좋네.
#idle.night
밤인데 공장은 안 자네.
밤에는 기계 소리가 더 크게 들려.
밤에 보니까 공장 불빛이 꽤 예쁘네.
여긴 이제 밤이네.
밤이라 별이 잘 보이네.
지금은 밤이라 태양 전지가 쉬는 시간이야.
깜깜해도 길은 찾을 만해.
밤에는 물류탑 불빛을 보고 길을 찾아.
여기가 밤이니까 행성 반대편은 낮이겠네.
#idle.sunrise
해 뜬다.
해가 막 올라오고 있어.
해가 낮아서 그림자가 길다.
이제 좀 밝아지네.
해가 뜨니까 태양 전지도 이제 일하겠네.
아침이라 그런지 공장이 좀 달라 보인다.
저쪽 지평선이 환해졌어.
해 뜨는 거 봤으니 오늘 일은 다 한 셈이야.
#idle.sunset
해 지네.
곧 어두워지겠다. 하던 일은 마저 하자.
노을이네. 잠깐 볼 만해.
해가 많이 기울었네.
해가 지평선에 거의 닿았어.
해가 지면 태양 전지는 퇴근이야.
해 질 때는 그림자가 길어져서 보기 좋더라.
땅은 어두운데 하늘은 아직 밝네.
행성 반대편은 지금 아침이겠지.
해는 퇴근하는데 우리는 야근이네.
#idle.ocean
여기서 낚시하면 물고기가 나올까.
육지보다 물이 더 많네.
여긴 땅이 좁아서 한 뼘도 아깝네.
여긴 바다가 많아서 토대가 많이 들겠네.
바다 건너에 공장을 지으려면 토대부터 깔아야겠네.
땅이 좁으니까 연구소는 위로 쌓는 게 좋겠어.
어디를 봐도 수평선이네.
바다를 메우려면 토사가 많이 필요해.
섬마다 공장을 하나씩 지으면 찾기 쉽겠다.
#idle.lava
덥네. 땅이 온통 빨개.
용암이 이렇게 많은데 제련기를 또 지어야 하다니.
여기면 지열 발전기를 지어도 되겠다.
여긴 그늘에 있어도 덥겠다.
용암은 탱크에 못 담겠지. 탱크가 녹을 테니까.
여긴 바닥 난방이 너무 세.
해가 져도 용암 때문에 환하겠다.
용암을 옆에 두고 석탄을 태우려니 좀 아깝네.
#idle.ice
여긴 춥겠다. 넌 안 추워?
> 괜찮아 = 잘됐네.
> 좀 추워 = 그럼 제련기 옆에 가 있어. 거긴 따뜻해.
얼음 밑에는 뭐가 있을까.
가만있으면 얼 것 같네.
이런 데선 제련기 열이 반갑네.
온통 얼음이라 물 퍼 올릴 데가 없겠네.
얼음 위에 제련기를 놓으면 얼음이 안 녹나 몰라.
메카를 타서 다행이야. 손은 안 시리거든.
이런 데선 화력 발전소 옆이 명당이겠네.
얼음이 반짝여서 눈이 부시네.
#idle.desert
모래가 벨트에 안 끼는 게 신기해.
여긴 물 구하기 어렵겠네.
사방이 모래라 타워가 없으면 길을 잃겠어.
계속 모래만 보니까 바다가 보고 싶네.
그늘이 없네. 큰 건물 옆에라도 서야겠다.
바다가 없으니 공장 지을 땅은 넉넉하네.
사막은 밤에 별이 잘 보여서 좋아.
모래가 이렇게 많은데 유리는 돌로 만들어야 하네.
넓어서 좋긴 한데 볼 게 없네.
#idle.gas
발 디딜 땅이 없는 행성은 좀 불안해.
가스 행성은 구름 밑에도 또 구름이겠네.
가스 행성은 저렇게 큰데 서 있을 땅은 없네.
가스 행성엔 못 내려. 땅이 없거든.
가스 행성 적도에는 궤도 수집기를 띄울 수 있어.
땅에 서 있는 게 이렇게 좋은 거였네.
가스 행성 구름은 가까이서 봐도 같은 색이야?
> 같아 = 그럼 멀리서 본 게 맞았네.
> 좀 달라 = 멀리서는 한 색으로만 보이던데.
저렇게 큰 행성에 공장을 하나도 못 짓다니 아깝네.
가스 행성 안은 바람이 엄청 세겠다.
#idle.green
땅도 있고 물도 있고, 지내기 좋은 데네.
여긴 경치가 좋네. 공장이 좀 미안할 정도야.
물가를 따라 한 바퀴 돌면 한참 걸리겠다.
땅이 넉넉해서 공장 지을 자리 고르기 좋네.
물이 가까워서 펌프 놓기 좋겠다.
바다는 다 메우지 말고 좀 남겨 두자.
공장 사이에 산책할 길 하나쯤은 있으면 좋겠다.
풀도 있고 나무도 있네. 다 베지는 말자.
#idle.barren
아무것도 없으니까 오히려 깔끔하네.
어딜 봐도 똑같아서 길 잃기 쉽겠다.
여긴 바람이 하나도 없네.
바람이 없으니 태양 전지를 쓰는 게 낫겠다.
바람 소리도 없으니까 진짜 조용하네.
여긴 바람이 없어서 풍력 발전기가 안 돌아.
바람이 없으니 먼지는 안 날리겠네.
너무 조용해서 내 발소리만 들려.
여긴 꼭 달 같네. 가 본 적은 없지만.
#idle.late
벌써 새벽이야. 공장은 내일도 그대로 있으니까 자고 와.
지금쯤이면 밖은 다 자겠네.
시계 봤어? 벌써 새벽이야.
졸리면 자고 와. 난 여기 있을게.
새벽이라 좀 조용히 할까?
> 괜찮아 = 그래. 하던 대로 할게.
> 조용히 해 줘 [quiet] = 알았어. 말 좀 줄일게.
불은 켜고 하는 거지? 눈 나빠져.
새벽에 지은 공장은 낮에 보면 꼭 이상하더라.
이 시간엔 따뜻한 차가 생각나네.
#idle.morning
아침이네. 밥은 먹고 하는 거지?
> 먹었어 = 그럼 됐어.
> 아직이야 = 먹고 와. 난 하던 일 하고 있을게.
아침 일찍부터 하네. 조용해서 좋다.
아침이네. 여기 해만 봐선 모르겠지만.
자고 일어나면 어제 못 본 실수가 보이기도 해.
아침엔 쉬운 일부터 하는 게 좋더라.
아직 오전이네. 시간 많아.
커피 마실 시간이네. 난 구경만 할게.
오늘 뭐 지을지 정하기 딱 좋은 시간이네.
잘 잤어?
> 잘 잤어 = 그럼 오늘은 좀 많이 하겠네.
> 못 잤어 = 무리하지 마. 천천히 해.
아침부터 뭘 지을지 생각 중이야.
#idle.meal
밥 먹었어?
> 먹었어 = 잘했어. 난 연료만 있으면 돼.
> 이제 먹으려고 = 그래. 천천히 먹고 와.
> 먹는 동안 쉬어 [rest] = 알았어. 그동안 나도 쉴게.
나는 석탄이면 되는데, 너는 밥 먹어야지.
밥 먹는 동안 나도 쉴까?
> 같이 쉬자 [rest] = 응. 하던 일 멈춰 둘게.
> 계속해 [work] = 그럼 난 일하고 있을게.
밥때 됐네. 챙겨 먹어.
오늘 메뉴는 뭐야?
> 밥이랑 국 = 든든하겠네.
> 면이야 = 맛있겠다.
> 아직 몰라 = 그게 제일 어려운 결정이지.
슬슬 배고플 시간이네. 난 연료만 있으면 되지만.
밥 먹고 오면 물건이 꽤 쌓여 있을 거야.
밥도 자동으로 나오면 편하겠다.
밥 먹으면서 좀 쉬어.
#idle.weekend
주말이네. 여기서 보내는 거야?
> 잠깐만 = 그래. 잠깐이라도 반갑네.
> 한참 있을래 = 주말 근무네. 수당은 없어.
주말엔 좀 천천히 해도 돼.
벌써 주말이네. 일주일 금방 간다.
주말에 별 보는 것도 괜찮지.
이번 주말엔 어디까지 해 볼까?
> 목표 정할래 [goal] = 주말에 할 일을 여기서 골라 줘.
> 그냥 구경 = 그것도 좋지. 주말이니까.
주말 시간은 평일보다 빨리 가는 것 같아.
기계들은 주말에도 안 쉬네.
주말엔 계획 없이 지어 보는 것도 좋더라.
주말이라 그런지 좀 걷고 싶네.
#idle.xmas
연구소를 높이 쌓으면 크리스마스트리 같겠다.
빨간색 큐브랑 초록색 큐브만 모으면 크리스마스 같겠네.
크리스마스네. 저장고에 리본만 묶으면 선물 상자야.
테슬라 타워에 전구를 달면 예쁠 텐데.
트리 꼭대기에 올릴 별은 많은데 너무 크네.
산타도 물류탑을 쓰면 편할 텐데.
솔라세일을 트리에 달면 반짝이겠다.
선물 배달은 화물 드론한테 맡기면 빠르겠네.
크리스마스엔 여기에도 눈이 오면 좋겠네.
메리 크리스마스. 선물은 없고 공장은 있어.
#idle.newyear
새해네. 올해도 공장이야.
새해 복 많이 받아. 전력도 많이 받고.
올해 첫날도 여기서 보내네.
새해 첫날이라 계획만 크게 세워 뒀어.
올해는 어디까지 지어 볼까?
> 스피어까지 [sphere] = 스피어 화면 열었어. 여기서 보자.
> 목표부터 보자 [goal] = 올해 첫 목표를 골라 줘.
해가 바뀌어도 여긴 그대로네.
새해 목표로 스피어 하나쯤은 어때.
새해 첫날이니까 천천히 하자.
새해에 가 보고 싶은 행성 있어?
> 바다 행성 = 좋지. 경치가 좋을 거야.
> 얼음 행성 = 춥겠다. 따뜻하게 입고 가.
> 여기가 좋아 = 나도 여기가 편해.
#idle.factory
심심해서 건물을 세어 봤어. {n}개더라.
네 거랑 내 거 합쳐서 건물이 {n}개야.
건물이 {n}개야. 하나씩 세면 해 지겠다.
이 행성에 건물이 {n}개 있어.
벨트까지 다 세면 건물이 {n}개네.
건물이 {n}개나 되네. 넌 뭐가 제일 좋아?
> 벨트 = 보고 있으면 시간 잘 가지.
> 연구소 = 밤에 보면 예쁘긴 해.
> 물류탑 = 드론 나는 거 보는 재미가 있지.
건물이 {n}개야. 이사는 못 가겠다.
{planet}에 건물이 {n}개나 있네.
#idle.power
전력은 계속 보고 있어. 필요한 만큼의 {n}%가 들어와.
지금 전력 충족률은 {n}%야.
전력은 {n}%야. 기계를 늘리면 또 바뀌겠지.
심심해서 전력을 봤어. {n}%네.
필요한 전기 중에 {n}%가 들어오고 있어.
제일 큰 전력망은 지금 {n}%야.
#idle.sphere
스피어가 얼마나 지어졌나 자꾸 보게 돼.
스피어는 땅에서 보는 게 좋아, 우주에서 보는 게 좋아?
> 땅에서 = 공장 위로 떠 있는 게 멋지지.
> 우주에서 = 통째로 보기엔 그게 낫겠네.
> 설계로 볼래 [sphere] = 여기선 돌려 가며 볼 수 있어.
별 주위에 뭘 짓는 것도 이제 익숙하네.
스피어에 들어간 재료를 땅에 쌓으면 산이 되겠다.
스피어를 보려면 고개를 들어야 해서 목이 아프네.
스피어가 예쁘게 보일 때 사진 찍어 둬.
스피어에서 보면 난 점으로도 안 보이겠지.
하늘에도 뭘 지을 수 있다니 신기하긴 해.
#idle.wait
{item} 기다리는 중이야. 심심하네.
> 지금 줄게 [give] = 고마워. 잘 쓸게.
> 좀 더 걸려 [later] = 그래. 당분간 안 물을게.
{item:이} 안 와서 기다리고 있어. 기다리는 것도 일이네.
{item:이} 언제 오려나. 시간이 안 가네.
{item:이} 조금이라도 들어오면 바로 시작할 텐데.
혹시 {item} 있어? 기다리는 중인데.
> 가방 볼게 [trade] = 있으면 여기서 옮겨 줘.
> 없어 = 그래. 좀 더 기다려 볼게.
{item} 구할 데가 또 있나 생각 중이야.
{item:이} 있어야 다음 일을 할 수 있어.
어디 {item} 남는 데 없나.
{item:은} 꼭 필요할 때만 없더라.
#idle.walk
걷는 중이야. 할 말은 딱히 없어.
걸으면서 생각하는 중이야. 저녁 메뉴는 아니고.
걷다 보면 도착하겠지.
걷다 보니 생각이 좀 정리되네.
걷는 김에 공장도 좀 둘러볼게.
걸어가면 날아갈 때 못 본 게 보여.
이만큼 걸었는데 아직도 남았네.
날아가면 빠른데 연료가 아까워서 걷는 중이야.
#idle.wind
바람 부네. 풍력 발전기는 좋아하겠다.
풍력은 연료를 안 넣어도 되니까 편해.
여긴 바람이 부니까 풍력 발전기를 쓸 수 있어.
바람은 벨트로 안 날라도 돼서 좋아.
풍력 발전기 도는 거 보고 있으면 졸려.
물류탑 위에 올라가면 바람이 시원하겠다.
바람 부는데 모자 썼으면 벌써 날아갔겠다.
#idle.long
오늘 두 시간 넘게 했네. 꽤 오래 했어.
두 시간 앉아 있었으면 다리 좀 펴.
꽤 오래 했네. 나도 좀 쉴까?
> 쉬어 [rest] = 그래. 좀 쉴게.
> 계속해 [work] = 알았어. 계속할게.
두 시간 넘게 같이 있었네.
오래 앉아 있으면 허리 아파. 자세 좀 고쳐.
두 시간 넘었네. 물 좀 마시고 해.
안 풀리는 게 있으면 좀 쉬었다 봐. 그럼 보이더라.
오늘 시작할 때랑 지금이랑 뭐가 제일 달라졌어?
> 공장 크기 = 많이 짓긴 했지.
> 내 계획 = 짓다 보면 꼭 바뀌더라.
#me.what
뭐 하고 있어?
지금 뭐 해?
하는 일 있어?
무슨 일 하는 중이야?
지금은 뭘 맡았어?
#me.need
뭐 부족한 거 있어?
뭐 모자란 거 없어?
도와줄 거 있어?
내가 뭐 가져다줄까?
내가 좀 도와줄까?
#me.where
어디야?
지금 어디 있어?
지도에서 어디를 보면 돼?
어느 쪽에 있어?
나랑 얼마나 떨어져 있어?
#me.factory
공장은 어때?
공장 상태 괜찮아?
멈춘 데 없어?
잘 돌아가고 있어?
공장 좀 둘러봤어?
#me.power
전력은 괜찮아?
전기 안 모자라?
전력 어때?
전기는 충분해?
전력 좀 봐 줄래?
#me.progress
얼마나 했어?
진행은 어때?
이제 얼마나 남았어?
어디까지 했어?
진도 좀 알려 줘.
#me.thanks
고마워.
수고했어.
애썼어.
덕분에 살았어.
덕분에 편했어.
#me.rest
좀 쉬어.
잠깐 멈춰 줘.
일단 쉬고 있어.
이쯤에서 쉬자.
하던 일 잠깐 멈춰 줘.
#me.go
다시 시작하자.
이제 움직여도 돼.
이어서 해 줘.
하던 일 계속하자.
다시 움직이자.
#say.what
나? {what}.
지금은 {what}.
{what}. 너는?
> 난 구경 중 = 구경도 좋지.
> 나도 일하는 중 = 그래. 서로 힘내자.
별건 아니고 {what}.
{what}. 지금은 그게 다야.
{what}. 넌 좀 어때?
> 나도 비슷해 = 그래. 하던 거 하자.
> 난 좀 바빠 [quiet] = 알았어. 말 좀 줄일게.
간단히 말하면 {what}.
#say.need.item
{item:이} 모자라. {n}개쯤.
> 지금 줄게 [give] = 고마워. 바로 쓸게.
> 지금은 없어 [later] = 알았어. 내가 구해 볼게.
{item} {n}개만 있으면 돼.
{item:이} 좀 필요해. {n}개 정도.
{item} {n}개가 필요해. 조금씩 줘도 돼.
> 나눠 줄게 [give] = 고마워. 주는 만큼 받을게.
> 다음에 [later] = 알았어. 나중에 다시 얘기하자.
{item} {n}개 부족해. 있는 만큼만 부탁해.
> 여기 있어 [give] = 고마워. 네 가방에서 가져갈게.
> 내가 써야 해 [later] = 그래. 네가 먼저 써.
> 좀 찾아볼게 = 고마워. 찾으면 동료 창에서 주면 돼.
지금 {item:을} 찾고 있어. {n}개 모자라.
{item} {n}개가 없어서 일이 늦어지고 있어.
남는 {item} 있으면 {n}개만 줘.
> 지금 건넬게 [give] = 고마워. 필요한 만큼만 가져갈게.
> 여분이 없어 [later] = 그래. 한동안은 안 물어볼게.
{item} {n}개만 더 있으면 좋겠어.
{item} 좀 나눠 쓰자. {n}개면 돼.
> 가져가 [give] = 고마워. 잘 쓸게.
> 가방 보자 [trade] = 여기서 {item} 옮길 수 있어.
> 다음에 줄게 [later] = 그래. 기다릴게.
#say.need.none
없어. 물어봐 줘서 고마워.
지금은 네가 줄 만한 건 없어. 괜찮아.
지금은 없어. 생기면 동료 창에 나올 거야.
괜찮아. 네 건 네가 그냥 갖고 있어.
내 건 따로 안 남겨 놔도 돼.
딱히 모자란 건 없어.
지금은 없어.
#say.where
{planet:이야}. 너한테서 {m}미터쯤 떨어져 있어.
> 표시해 줘 [mark] = 화면에 내 위치 표시했어.
> 이쪽으로 와 [come] = 알았어. 지금 갈게.
너랑 같은 행성이야. {m}미터쯤 떨어져 있어.
여기는 {me}. 너한테서 {m}미터쯤 떨어져 있어.
> 위치 볼래 [mark] = 화면에 표시한 데가 나야.
> 내게 와 [come] = 지금 네 쪽으로 갈게.
직선으로 재면 {m}미터야.
{planet}에 있어. {m}미터만 오면 돼.
우리 둘 다 {planet}에 있어. {m}미터 거리야.
직선으로 {m}미터쯤이야. 걸어오면 좀 더 멀 거야.
#say.where.far
{planet}에 있어.
{planet:이야}. 너랑은 다른 행성이야.
지도에서 {planet} 찾아보면 돼.
{planet}에 와 있어. 할 말 있으면 무전으로 해.
{planet}에 있어. 위치 표시해 줄까?
> 찍어 줘 [mark] = 응. 화면에 표시했어.
> 행성만 알면 돼 = 그래. {planet:이야}.
여긴 {planet:이야}. 거기서 보여?
> 보여 = 그럼 손 흔들어 줄게.
> 어딘지 찍어 줘 [mark] = {planet}에 표시해 뒀어.
여기는 {me}. 지금 {planet}에 있어.
지금은 {planet:이야}. 좀 멀리 왔어.
#say.where.space
지금 날아가는 중이라 거리는 잘 모르겠어.
지금은 날고 있어서 위치가 계속 바뀌어.
행성 사이를 날고 있어. 내리면 다시 물어봐.
지금 우주에 나와 있어.
착륙해야 정확한 위치를 말할 수 있어.
아직 가는 길이야. 우주 한가운데네.
#say.factory.ok
내가 본 데는 다 잘 돌아가.
딱히 문제는 없어 보여.
멈춰 있는 기계는 못 봤어.
눈에 띄는 문제는 아직 없어.
다 본 건 아닌데 지금까지는 괜찮아.
기계는 다 도는데, 얼마나 나오는지는 따로 봐야 해.
괜찮아. 다들 일하고 있어.
공장은 별일 없어.
#say.factory.bad
{what} {n}대가 멈춰 있더라. 재료가 없는 걸지도 몰라.
{what} {n}대가 멈춰 있어. 나가는 벨트가 막혔을 수도 있어.
아까 보니까 {what} {n}대가 멈춰 있었어.
{what} {n}대가 안 돌아. 왜 그런지는 아직 몰라.
{what} {n}대가 안 돌던데, 일부러 멈춘 거야?
> 일부러 그랬어 = 그럼 됐어.
> 아니야 = 그럼 재료랑 전기부터 봐야겠네.
{what} {n}대가 놀고 있어.
{what} {n}대가 멈췄어. 전기가 모자란 걸지도 몰라.
#say.power.ok
괜찮아. 필요한 전기의 {n}%가 들어와.
전력은 {n}%야. 거의 모자라지 않아.
지금 {n}%라서 크게 모자라진 않아.
지금은 {n}%야. 여유가 얼마나 되는지는 더 봐야 해.
{n}%야. 전기는 급하지 않아.
전력이 {n}%면 이 정도로 괜찮아.
지금은 {n}%야. 기계를 더 지으면 떨어질 거야.
전력은 {n}%쯤이야. 계속 이러면 좋겠네.
제일 큰 전력망이 {n}%야. 괜찮은 편이지.
#say.power.low
모자라. {n}%밖에 안 들어와.
전기가 부족해. 필요한 만큼의 {n}%야.
전력이 {n}%야. 발전소에 연료는 있어?
> 연료 있어 = 그럼 발전기가 모자란 거네.
> 내가 채울게 = 고마워. 그럼 좀 나아질 거야.
> 발전기 늘려 줘 [power] = 알았어. 발전기를 더 지을게.
전력이 {n}%라서 기계가 다 느려졌어.
필요한 만큼 전기가 안 나와. 지금 {n}%야.
지금 {n}%야. 발전기 좀 더 지을까?
> 그래 부탁해 [power] = 알았어. 자리부터 찾을게.
> 잠깐만 [later] = 알았어. 그 얘기는 미뤄 둘게.
{n}%야. 다른 것보다 전기부터 늘려야겠어.
{n}%야. 전선이 끊긴 데가 있을지도 몰라.
빠듯해. {n}%야. 발전기가 더 있어야 해.
> 발전기 더 놔 줘 [power] = 알았어. 더 지을게.
> 내가 할게 [later] = 그래. 그럼 맡길게.
#say.power.none
지금은 전력을 확인할 수가 없어.
아직 이 행성엔 전력망이 없는 것 같아.
발전기부터 지어야 전력을 볼 수 있어.
아직 전력망이 없어서 볼 게 없어.
여긴 아직 전기를 안 쓰고 있어.
전기를 쓰는 데가 아직 없는 것 같아.
#say.progress
목표까지 {n}%쯤 왔어.
{n}% 했어. 나쁘지 않지.
{n}% 했어. 먼저 할 일 있으면 말해.
> 목표를 바꿀래 [goal] = 여기서 다시 골라 줘.
> 잠깐 와 줘 [come] = 그래. 잠깐 갈게.
> 그대로 해 [work] = 응. 계속할게.
이번 목표는 {n}% 했어.
{n}%야. 얼마나 더 걸릴지는 모르겠어.
지금 {n}%야. 목표를 바꿀 거야?
> 바꾸자 [goal] = 여기서 골라 줘.
> 계속하자 [work] = 그래. 하던 거 계속할게.
지금 {n}%야. 서두르지 않고 하고 있어.
{n}% 끝났어. 남은 것도 하던 대로 할게.
#say.progress.early
이제 막 시작해서 아직 보여 줄 게 없어.
아직 0%야. 이제 시작했거든.
아직 1%도 안 됐어. 좀 기다려 줘.
얼마나 걸릴지는 아직 모르겠어.
아직 한참 멀었어. 준비하는 중이야.
0%야. 준비할 게 먼저 좀 있어.
아직은 시작 단계야.
#say.progress.none
지금은 따로 맡은 목표가 없어.
아직 정해진 목표가 없어. 하나 골라 줄래?
> 일 정할게 [goal] = 여기서 하나 골라 줘.
> 아직 안 정했어 = 그래. 정하면 말해 줘.
> 나중에 하자 [later] = 응. 다음에 얘기하자.
목표를 정해야 얼마나 했는지 말해 줄 수 있어.
지금은 내가 알아서 하는 중이라 따로 목표가 없어.
맡은 목표가 없어. 동료 창에서 정해 주면 돼.
맡은 목표가 없는데, 지금 정할래?
> 그래 [goal] = 여기서 골라 줘.
> 일단 쉬어 [rest] = 그래. 쉬고 있을게.
지금은 정해 둔 목표가 없어.
> 일 맡길게 [goal] = 좋아. 여기서 골라 줘.
> 같이 걷자 [follow] = 그래. 따라갈게.
#say.thanks
별말을.
응. 뭘 이런 걸로.
할 일 한 거야.
됐어. 서로 돕는 거지.
그래. 너도 수고했어.
나도 고마워.
그 정도는 같이 해야지.
또 맡길 일 있어?
> 하나 있어 [goal] = 여기서 골라 줘.
> 지금은 없어 = 그래. 생기면 말해.
둘이 하는 일이잖아.
나도 덕분에 편했어.
#say.rest
알겠어. 쉬고 있을게.
응. 하던 일 멈출게.
그럼 좀 쉴게.
좋지. 다시 시킬 땐 동료 창을 열면 돼.
응. 잠깐 숨 돌릴게.
그럼 여기까지 하고 기다릴게.
다시 하자고 할 때까지 쉴게.
그럼 쉬는 시간이네.
잠깐 머리 좀 식힐게.
#say.go
응. 이어서 할게.
알겠어. 다시 시작할게.
그래. 푹 쉬었어.
응. 아까 하던 데부터 할게.
그래. 일할 시간이네.
하던 거 마저 할게.
좋아. 다시 일하자.
#say.busy
지금도 하고 있어.
응, 아까부터 하고 있었어.
응. 이대로 계속할게.
이미 하는 중이야. 다른 일로 바꿀까?
> 바꿀래 [goal] = 여기서 골라 줘.
> 계속해 [work] = 그래. 계속할게.
안 쉬고 일하는 중이야.
멈춘 적 없어. 계속하고 있어.
일하는 중이야. 넌 어때?
> 나도 바빠 = 그래. 서로 힘내자.
> 좀 도와줘 [goal] = 뭘 도울지 여기서 골라 줘.
#say.resting
이미 쉬고 있어.
지금 쉬는 중이야.
응, 계속 쉴게.
하던 일은 이미 멈췄어.
쉬는 김에 다음 일이나 생각해 둘게.
이미 쉬고 있어. 계속 쉴까, 다시 일할까?
> 하던 일 해 [work] = 알았어. 다시 일할게.
> 계속 쉬어 = 그래. 더 쉴게.
알겠어. 이대로 기다릴게.
지금 아무것도 안 하고 있어.
그럼 좀 더 쉴게.
#now.idle
잠깐 대기 중
다음 일 기다리는 중
할 일 찾는 중
작업 대기 중
#now.pause
쉬는 중
작업 일시 정지
잠시 휴식 중
다시 시작할 때까지 대기 중
작업 멈춤
#now.done
목표 달성
작업 완료
부탁받은 일 완료
담당 작업 완료
이번 목표 완료
#now.landing
착륙하는 중
땅으로 내려가는 중
현장에 착륙하는 중
착륙 준비 중
고도를 낮추는 중
#now.flying
현장으로 날아가는 중
날아서 이동 중
날아가는 중
목적지까지 날아가는 중
비행 중
#now.detour
길을 돌아가는 중
막힌 길을 피하는 중
다른 길로 가는 중
장애물을 돌아가는 중
먼 길로 돌아가는 중
#now.refuel
연료 채우는 중
연료 보충 중
연료 챙기는 중
연료칸을 채우는 중
에너지 보충 중
#now.fuelwait
에너지가 차기를 기다리는 중
충전될 때까지 쉬는 중
충전 대기 중
에너지 회복 대기 중
#now.pickup
{item} 챙기는 중
재료 챙기는 중
가져갈 물건을 챙기는 중
필요한 물건 꺼내는 중
#now.pickupwalk
{item} 가지러 가는 중
재료 가지러 가는 중
물건 받으러 가는 중
재료 있는 곳으로 이동 중
필요한 물건 가지러 가는 중
#now.waititem
{item} 기다리는 중
재료 기다리는 중
모자란 재료 기다리는 중
재료 도착 대기 중
부품 기다리는 중
#now.waitbox
저장고에 자리가 나기를 기다리는 중
상자가 비기를 기다리는 중
상자가 꽉 차서 기다리는 중
저장 공간 부족
#now.expand
공장 넓힐 자리 찾는 중
더 지을 자리 찾는 중
생산을 늘릴 곳을 찾는 중
새 공장 지을 땅 살피는 중
#now.checkrun
제품이 제대로 오는지 확인 중
새 공장이 잘 도는지 보는 중
제품이 나오는지 확인 중
기계가 잘 도는지 살피는 중
#now.gather
재료 캐는 중
직접 채집하는 중
주변에서 재료를 캐는 중
필요한 재료를 손으로 캐는 중
{item} 캐는 중
#now.gatherfuel
연료 구하는 중
직접 땔감 모으는 중
땔감 수집 중
연료로 쓸 재료 모으는 중
움직일 때 쓸 연료 모으는 중
#now.mine
광석 캐는 중
광맥에서 캐는 중
광석 모으는 중
직접 광석을 캐는 중
#now.carrycube
큐브 나르는 중
연구할 큐브 옮기는 중
연구 재료 운반 중
큐브 운반 중
연구소에 큐브를 가져가는 중
#now.carry
재료 나르는 중
짐을 옮기는 중
필요한 곳으로 나르는 중
재료 들고 이동 중
{item} 나르는 중
#now.walkpickup
재료 챙기러 걸어가는 중
물건 가지러 걷는 중
물건 가지러 가는 중
재료 있는 쪽으로 가는 중
짐 찾으러 가는 중
#now.walksite
작업할 곳으로 가는 중
지을 자리로 이동 중
건물 놓으러 걸어가는 중
공사할 곳으로 가는 중
작업 현장으로 이동 중
#now.walk
이동 중
걸어가는 중
걸어서 이동 중
목적지로 걷는 중
#now.sitewait
지을 자리가 나기를 기다리는 중
지을 땅을 기다리는 중
지을 땅 부족
빈 곳이 생길 때까지 대기 중
#now.siteblocked
막힌 자리를 다시 확인하는 중
지을 자리에 장애물 있음
지을 자리가 막힘
지을 자리 다시 확인 중
막힌 곳 확인 중
#now.polemove
전력 타워 위치 조정 중
전력 설비 위치 변경 중
전력 타워 옮기는 중
전력 타워 자리 바꾸는 중
#now.sitecheck
지을 자리 찾는 중
건물 위치 검토 중
쓸 만한 땅을 찾는 중
주변에 빈 곳이 있나 살피는 중
놓을 자리 확인 중
#now.siteminer
채굴할 자리 찾는 중
광맥을 살피는 중
채굴기 놓을 곳을 찾는 중
광석 캘 자리 확인 중
광산 지을 자리 확인 중
#now.build
설비 짓는 중
건물 올리는 중
필요한 설비를 세우는 중
공사 중
{item} 짓는 중
#now.craft
{item} 만드는 중
직접 만드는 중
부품 만드는 중
재료 가공하는 중
#now.stock
자주 쓰는 재료 채워 두는 중
예비 부품 모으는 중
자주 쓰는 물건을 비축하는 중
필요한 만큼 모아 두는 중
#now.power
전력 늘리는 중
발전 설비 늘리는 중
발전 설비 짓는 중
전력 공급 준비 중
부족한 전력을 채우는 중
#now.connect
벨트 잇는 중
물건 보낼 벨트 잇는 중
벨트 설치 중
끊긴 벨트 잇는 중
#now.route
길 찾는 중
지나갈 길을 살피는 중
벨트 놓을 길 찾는 중
경로 확인 중
#now.cube
큐브 확인 중
큐브 공장 돌보는 중
연구용 큐브 챙기는 중
큐브 만드는 기계 점검 중
#now.research
연구 챙기는 중
연구 진행 상황 확인 중
연구가 잘 되나 살피는 중
연구소 확인 중
기술 연구 진행 중
#now.inbound
들어올 재료를 기다리는 중
물건 도착 대기 중
들어올 물건 기다리는 중
재료 도착 기다리는 중
짐이 올 때까지 대기 중
#now.line
생산 라인 짓는 중
생산 설비 연결 중
공장 건설 중
기계 놓을 자리 잡는 중
#now.prepare
다음 작업 준비하는 중
이어서 할 일 준비 중
다음 작업에 쓸 재료를 챙기는 중
다음에 할 일 확인 중
#now.next
다음 할 일 고르는 중
뭐부터 할지 정하는 중
남은 일 확인 중
이어서 할 일을 찾는 중
#now.remodel
기존 설비 개조 중
공장 배치를 다시 정리하는 중
기존 설비 손보는 중
기존 공장 개조하는 중
공장 일부를 바꾸는 중
#now.remodeldone
기존 공장 개조 완료
공장 배치 정리 완료
설비 개조 완료
기존 설비 개조 완료
#order.side
스피어는 잠깐 멈추고 이것부터 할게.
알았어. 하던 일은 잠깐 미뤄 둘게.
스피어 공사는 잠깐 멈출게. 지은 건 그대로 있어.
스피어는 어디 안 가. 이것부터 할게.
급한 게 먼저지. 스피어는 나중에 이어서 할게.
부탁한 일부터 먼저 할게.
부탁한 일 끝내고 스피어를 이어서 지을게.
#order.back
이제 스피어로 돌아갈게.
하던 스피어 마저 할게.
스피어를 아까 멈춘 데부터 다시 지을게.
딴 일은 끝났어. 다시 스피어야.
그럼 스피어 이어서 할게.
부탁한 일은 끝났으니 다시 스피어 지을게.
#hand.over
여기 {item:이야}. 세어 봐도 돼.
자, {item}. 배달비는 됐어.
가져왔어. {item} {n}개.
{item} {n}개 네 가방에 넣었어.
{item} 네 가방에 넣어 뒀어.
{item} 건넸어. 바로 써도 돼.
주문한 {item} 왔어.
{item} 배달 왔어. 따끈하진 않아.
가져왔어. 더 필요한 거 있어?
> 다음 주문 [goal] = 뭐가 필요한지 골라 줘.
> 가방 좀 보자 [trade] = 그래. 여기서 보면 돼.
> 이걸로 됐어 = 그래. 필요하면 또 말해.
부탁한 거 가져왔어. 흘린 건 없어.
#hand.full
네 가방이 꽉 찼어. 조금만 비워 줘.
네 가방을 한 칸만 비워 주면 {item} 줄게.
네 가방에 안 들어간 건 내가 들고 있을게.
네 가방부터 정리하고 천천히 받아도 돼.
{item:은} 네 가방이 비면 그때 줄게.
{item} 내가 들고 있어. 자리 생기면 줄게.
네 가방에 빈자리가 없네. 생길 때까지 기다릴게.
#hand.far
{item} 챙겨 놨어. 만나면 줄게.
{item:은} 같은 행성에 있을 때 줄게.
둘 다 땅에 내려와 있어야 {item:을} 줄 수 있어.
만날 수 있게 되면 {item} 가져갈게.
{item} 배달은 좀 미룰게. 지금은 만날 수가 없어.
만날 때까지 {item:은} 내가 갖고 있을게.
{item} 주려는데 네가 너무 멀리 있어.
{item} 들고 기다릴게. 천천히 와.
#launch.layer
쏠 궤도를 다시 정했어. 있던 설계는 그대로야.
스피어 설계를 다시 확인했어. 거기에 맞춰서 쏠게.
네 설계는 안 건드리고 내 발사 계획만 고쳤어.
궤도를 다시 확인했어. 발사는 계속할게.
스피어 발사 계획을 다시 맞췄어.
로켓이랑 솔라세일을 어디로 쏠지 다시 정했어.
#launch.wait
스피어 설계가 내 계획이랑 안 맞아서 발사를 멈췄어.
발사는 잠깐 멈췄어. 스피어 궤도부터 확인해야 해.
발사를 멈췄어. 스피어 설계 한번 볼래?
> 지금 보자 [sphere] = 응. 설계 화면 열었어.
> 잠시 뒤에 [later] = 그래. 당분간 안 물을게.
이대로는 로켓을 못 쏴. 스피어 화면 열어 줄까?
> 열어 봐 [sphere] = 응. 궤도랑 층을 확인해 봐.
> 됐어 [later] = 알았어. 나중에 다시 얘기하자.
발사하려는데 문제가 생겼어. 동료 창에 적어 놨어.
스피어 발사를 미뤘어. 설계가 바뀐 데 있나 봐 줘.
> 내가 볼게 [sphere] = 여기서 확인하면 돼.
> 다음에 [later] = 그래. 기다릴게.
#bag.full
내 가방에 더 넣을 데가 없네.
내 가방에 다 들어가진 않겠어.
이만큼은 내 가방에 안 들어가.
내 가방이 꽉 찼어. 무거워서가 아니라 자리가 없어서 그래.
다 받아 두기엔 내 가방이 좀 작네.
#bag.stow
{item} {n}개는 내 보관함에 뒀어.
내 보관함에 {item} {n}개 넣었어.
{item} {n}개, 내 상자에 넣어 놨어.
가방에서 내 보관함으로 {item} {n}개 옮겼어.
{item} {n}개는 나중에 쓰려고 내 상자에 뒀어.
가방이 무거워서 {item} {n}개는 내 상자에 뒀어.
가방이 무거워서 {item} {n}개를 내 상자에 넣었어.
{item} {n}개는 당장 안 쓰니까 내 상자에 넣어 둘게.
#now.site
빈 땅 찾는 중
건설 위치 확인 중
공장 지을 자리 검토 중
지을 수 있는 자리 확인 중
빈자리 찾는 중
#cube
큐브가 나왔어. {item:이야}.
{item:이} 나왔어. 이제 연구에 쓸 수 있겠네.
처음 보는 색이네. {item:이야}.
큐브 종류가 하나 늘었네. 연구할 것도 늘겠다.
{item} 하나 완성했어.
#player.build.other
이번엔 {what:을} 놓네.
뭐 놓나 했더니 {what:이네}.
거기엔 {what:을} 짓는구나.
뭐 하나 또 짓는구나.
{what} 놓기 좋은 자리네.
그 건물은 거기에 두는 게 편해?
> 편해 = 그럼 잘 골랐네.
> 시험 중이야 = 그래. 아니면 옮기면 되지.
이 근처를 새로 꾸미는 거야?
> 전부 바꿀래 = 그럼 꽤 바빠지겠네.
> 여기만 = 그래. 하나씩 하면 되지.
또 뭐가 생기네. 구경 좀 할게.
#first.other
첫 {item:이네}. 이런 것도 짓는구나.
{item} 처음 놓네. 옆에는 뭐 지을 거야?
> 같은 거 하나 더 = 나란히 두면 보기 좋지.
> 비워 둘래 = 그래. 지나다닐 길도 있어야지.
{item:을} 이렇게 가까이서 보는 건 처음이야.
{item:이} 이렇게 생겼구나.
{item} 지었네. 앞으로 자주 보겠다.
#bench.hand
지금은 작업대를 못 써서 {item} {n}개는 손으로 만들게.
작업대를 쓸 수가 없네. {item} {n}개는 그냥 손으로 할게.
지금 쓸 작업대가 없어. {item} {n}개는 내가 직접 만들게.
작업대를 기다렸는데 안 되네. {item} {n}개는 직접 만들게.
작업대를 기다리다간 늦겠어. {item} {n}개는 손으로 만들게.
쓸 만한 작업대가 없네. {item} {n}개는 손으로 할게.
#belt.long.start
재료가 멀리 있어서 벨트가 길어. {item} 공장까지 {n}칸이야.
{item} 공장까지 벨트가 {n}칸이나 필요해.
{item} 공장까지 벨트를 {n}칸 깔게.
재료가 꽤 멀리 있네. {item} 공장까지 {n}칸이야.
벨트 {n}칸이면 {item} 공장까지 닿겠네.
{item} 재료는 멀리서 끌어올게. 벨트로 {n}칸이네.
벨트를 {n}칸이나 깔아야 하네. {item} 재료가 머니까.
#belt.long.done
{item} 재료 나르는 벨트 다 깔았어. {n}칸이야.
{item} 공장까지 벨트 {n}칸을 이었어.
벨트를 다 깔고 세어 보니 {n}칸이네. {item} 재료가 이리로 와.
{item} 공장까지 벨트 {n}칸 다 깔았어.
긴 벨트가 드디어 {item} 공장까지 닿았어. {n}칸이야.
벨트 {n}칸 다 이었어. 이제 {item} 재료가 들어올 거야.
벨트가 {n}칸이라니. {item} 하나 만들기 힘드네.
#stuck.again
하던 공사가 한참 안 풀려서 계획을 다시 세울게.
하던 공사가 이대로는 안 되네. 처음부터 다시 해 볼게.
{item} 공사가 좀 꼬였어. 다시 해 볼게.
{item} 공사가 계속 제자리야. 계획부터 다시 볼게.
하던 공사가 막혔어. 다른 방법으로 해 볼게.
공사 하나에 너무 오래 걸렸어. 계획을 바꿔 볼게.
{item} 공사를 하다가 막혀서 방법을 바꾸려고 해.
#stuck.leave
하던 공사가 또 막혔어. 이건 나중에 할게.
하던 공사가 다시 해 봐도 안 되네. 일단 다른 일부터 할게.
{item} 공사는 또 막혔어. 좀 미뤄 둘게.
{item} 공사는 다시 해도 안 되네. 나중에 다시 볼게.
막힌 공사는 순서를 좀 뒤로 미룰게.
{item} 공사는 뒤로 미뤘어. 다른 것부터 할게.
막힌 공사를 계속 붙잡고 있어 봐야 소용없겠어. 다른 일 할게.
#repair.refused
네가 치운 {item} 자리가 막혀서 나머지만 돌릴게.
{item} 다시 놓을 자리가 없어. 그냥 없이 돌릴게.
{item} 있던 자리에 다른 게 생겼네. 그거 없이 돌릴게.
{item} 놓을 데가 없어졌네. 남은 기계로 해 볼게.
자리가 막혀서 {item:은} 빼고 돌릴게.
{item} 자리를 다른 게 차지했네. 나머지는 그대로 둘게.
{item:을} 다시 놓으려는데 뭐가 걸려. 거긴 비워 둘게.
네가 치운 자리에 뭐가 있어서 전처럼은 못 고치겠어. 되는 만큼만 돌릴게.
#ground.given
이 자리를 쓰려나 보네. 남은 {n}개는 내가 치울게.
내 공장을 치우는 거구나. 나머지 {n}개도 치우고 다른 데 지을게.
이 땅은 비워 줄게. 내 건물 {n}개만 더 치우면 돼.
내 공장은 다른 데 지을게. 여기 남은 {n}개는 치울게.
남은 {n}개는 내가 가져갈게. 땅은 네가 써.
여긴 네가 쓰고 난 다른 데로 갈게. {n}개만 정리하면 돼.
이 자리는 너 줄게. 남은 {n}개도 치워 줄게.
#bench.start
작업대에 {item} {n}개를 맡겼어.
직접 만들기엔 많아서 {item} {n}개를 작업대에 맡겼어.
작업대에 {item} 제작을 맡겼어.
{item} 만드는 건 작업대에 맡길게.
이번 {item:은} 작업대에서 만들게.
{item:이} {n}개나 필요해서 작업대를 쓰기로 했어.
{item:은} 기계한테 맡겼어. 난 다른 일 할게.
작업대에 일거리가 생겼어. {item} {n}개야.
작업대에서 {item} 나올 때까지 좀 기다려야 해.
{item} 만드느라 작업대 좀 쓸게.
#bench.done
{item:이} 다 나왔어. 이제 쓰면 돼.
작업대 덕분에 {item:은} 손으로 안 만들었어.
맡겨 둔 {item:이} 다 나왔어.
작업대에서 {item} {n}개를 다 만들었어.
작업대에서 기다리던 {item:이} 나왔네.
{item} {n}개 나왔어. 기계가 하니까 빠르네.
작업대에서 만들던 건 다 끝났어.
#bench.none
작업대 놓을 데를 못 찾았어.
여긴 작업대 놓을 자리가 마땅치 않네.
작업대 놓을 자리가 없으니 손으로 만들어야겠다.
작업대 자리는 나중에 다시 찾아볼게.
작업대 놓을 자리를 더 멀리서 찾아봐야겠어.
자리가 없어서 작업대는 일단 미뤘어.
땅은 넓은데 작업대 하나 놓을 데가 없네.
#stock.refill
{item} 모자란 데에 {n}개 채워 넣었어.
{item} 보충했어. 내 가방에서 {n}개 꺼냈어.
{item:이} 떨어져 가길래 좀 채워 뒀어.
{item} 채워 놨어. 이제 꺼내 쓰기 편할 거야.
내 가방에 있던 {item} {n}개를 넣어 뒀어.
{item} 채워 뒀어. 얼마나 갈지는 모르겠네.
{item:을} 넣어 두니 가방이 좀 가벼워졌어.
#trip.skip
{item:이} 남아 있네. 다른 행성까지 안 가도 되겠어.
다른 행성에 가려고 했는데 {item:이} 충분하네.
{item:은} 여기 있는 걸로 충분해. 멀리 안 가도 돼.
{item:은} 멀리 가서 구할 필요 없겠어.
여기서 {item:을} 찾았어. 다른 행성까지 안 날아가도 되겠네.
출발하기 전에 {item} 재고를 봤더니 충분하네. 연료 아꼈다.
다른 행성 가는 건 취소했어. 있는 {item:으로} 되겠네.
떠나기 전에 창고를 봤더니 {item:이} 있네. 안 가도 되겠어.
#mine.fuel
{planet} 광산에 발전기를 돌려 놨어. 연료는 {n}개 있어.
{planet} 광산에 {item} {n}개를 두고 왔어. 채굴기가 돌아가.
{planet} 광산은 이제 핵융합 발전기로 돌아가.
{planet} 광산은 발전기 한 대면 충분하더라.
{planet} 광산에 {item} {n}개를 채워 뒀어. 한동안 괜찮겠어.
{planet} 광산에 연료 넣었어. 벌써 돌아가네.
{planet} 광산 발전기 옆에 연료 상자도 뒀어.
#mine.refuel
{planet} 광산에 연료 더 넣었어. 지금 {n}개야.
광산에 {item} 더 넣었어. 이제 {n}개야.
{planet} 광산에 연료 채워 놨어.
{planet} 광산 연료가 다시 {n}개가 됐어.
{planet} 광산에 들러서 연료 좀 보탰어.
이제 {planet} 광산에 연료가 {n}개 있어.
{planet} 광산에 {item:을} 더 두고 왔어.
남은 것까지 합쳐서 {planet} 광산 연료는 {n}개야.
광산 연료 채웠어. 한동안 괜찮겠네.
#import.moved
물류탑에서 {item} 받는 칸을 옮겼어.
{item:은} 이제 물류탑 다른 칸으로 들어와.
물류탑 칸이 바뀌어서 {item} 받을 칸을 새로 정했어.
물류탑에 {item} 받을 칸을 새로 만들었어.
{item} 받는 칸이 바뀌었어. 물류탑에서 확인해 봐.
#import.reserve
티타늄이 모자라서 다른 공사는 잠깐 미뤘어.
티타늄은 물류탑 지을 것부터 남겨 둘게.
티타늄이 부족해서 급하지 않은 공사는 기다려야 해.
티타늄이 빠듯해. 새 공장은 좀 나중에 지을게.
지금은 티타늄을 아껴야 해. 다른 공사는 미룰게.
티타늄이 들어올 때까지 다른 공사는 쉬어.
#import.fetch
티타늄 광석은 직접 가지러 가는 중이야.
티타늄 광석이 모자라서 내가 직접 가지러 가.
티타늄 광석 가지러 출발했어.
티타늄 광석이 필요해서 직접 나섰어.
티타늄 광석 때문에 잠깐 다녀올게.
#import.leave
{item:이} 모자라서 {planet:으로} 출발했어.
{item} 구하러 {planet:으로} 가는 중이야.
{planet}에 {item} 캐러 갈게. 여긴 모자라거든.
{planet}에 {item} 캘 곳을 만들러 갈게.
{item} 때문에 {planet}에 다녀올게.
{item} 더 가져오려고 {planet:으로} 떠났어.
#import.landed
{item} 실은 첫 화물선이 들어왔어.
방금 {item:이} 처음으로 도착했어.
첫 화물선이 {item:을} 내려놨어.
이제 {item:이} 화물선으로 들어오기 시작했어.
{item} 실은 첫 화물선이 도착했네.
{item} 첫 배송 확인했어. 이제 계속 올 거야.
기다리던 {item:이} 왔어. 첫 배달이네.
#ships.fetch
{planet}까지는 여기서 화물선을 보낼게.
{item:은} 화물선으로 실어 올 거야.
{item} 실어 올 화물선은 여기 있는 걸 쓸게.
{planet}에는 화물선을 안 둬도 돼. 여기서 보내면 되니까.
화물선은 여기서 충전해서 {planet:으로} 보낼게.
{item:은} 여기 화물선이 가지러 가는 게 낫겠어.
#skip.row
{item:은} 네가 만든 걸로 충분하겠어.
{item} 공장은 안 지을게. 이미 충분하네.
{item:이} 이미 있는 줄 모르고 공장을 또 지을 뻔했네.
{item} 공장을 안 지어도 되니까 땅도 아끼겠네.
{item} 공장 지을 재료는 다른 데 쓸게.
{item:이} 더 필요해지면 그때 공장을 지을게.
짓기 전에 {item} 재고부터 보길 잘했네.
#ice.giant
{planet}에서 고체 메탄 구할 수 있어.
고체 메탄 있는 데 찾았어. {planet:이야}.
{planet}에 궤도 수집기를 띄우면 고체 메탄을 모을 수 있어.
고체 메탄은 {planet}에 있더라.
{planet:을} 기억해 둬. 고체 메탄이 나오는 데야.
#ore.short
남은 {item} 광맥으로는 모자랄 것 같아.
{item} 캘 데를 더 찾아봐야겠어.
계산해 보니 {item:이} 좀 모자라겠어.
{item:이} 필요한 양의 {n}%밖에 안 남았어.
{item} 모자라겠네. 다른 행성도 봐야겠어.
{item} 아껴 써야겠어. 광맥이 얼마 안 남았네.
#fireice.use
그래핀은 고체 메탄으로 만들게.
고체 메탄으로 그래핀을 만들면 수소도 같이 나와.
이번 그래핀에는 황산 대신 고체 메탄을 쓸게.
고체 메탄 쓸 데가 생겼어. 그래핀 만들 거야.
고체 메탄을 쓰면 흑연을 아낄 수 있어.
고체 메탄은 화학 정제소에 넣으면 그래핀이 돼.
#solar.site
{planet}에는 바람이 없어서 풍력은 못 써.
{planet}에는 태양 전지를 깔아야겠어.
{planet:은} 바람이 없어. 태양 전지 패널이 낫겠어.
{planet}에서는 햇빛으로 전기를 만들게.
{planet}에서는 바람 대신 햇빛을 쓸게.
{planet} 갈 때 풍력 발전기는 안 챙겨도 되겠다.
#say.again.what
또 물어보네. {what}.
지금 이 순간엔 {what}.
또 궁금해? {what}.
아까도 물었잖아. {what}.
내가 하는 일? {what}.
{what}. 내 위치도 볼래?
> 표시해 줘 [mark] = 화면에 표시했어.
> 일만 궁금했어 = 그래. 그게 다야.
응, {what}. 별일 없어.
#say.again.need
{item} {n}개면 돼. 그 이상은 안 줘도 돼.
필요한 건 하나뿐이야. {item} {n}개.
아직도 {item:이} {n}개 모자라.
뭐 하나 주려면 {item:을} 줘. {n}개까지 받을게.
> 지금 건넬게 [give] = 고마워. 필요한 만큼만 받을게.
> 다음에 줄게 [later] = 그래. 한동안은 안 물어볼게.
{item:은} 조금씩 줘도 돼. 다 합쳐서 {n}개야.
> 조금 줄게 [give] = 고마워. 조금이라도 도움이 돼.
> 나중에 줄게 [later] = 그래. 급하진 않아.
내가 찾는 건 {item} {n}개야.
{item:이} {n}개 더 있어야 해.
#say.again.where
지금은 너한테서 {m}미터야.
{m}미터쯤이야. 움직이면 또 달라져.
같은 행성에 있어. {m}미터쯤 떨어져서.
{planet}에 있어. 너랑 {m}미터쯤 떨어져 있네.
{m}미터야. 나 찾는 중이야?
> 위치 보여 줘 [mark] = 화면에 내 위치 표시했어.
> 네가 와 [come] = 알았어. 내가 갈게.
방금 재 보니 {m}미터였어.
찾기 힘들면 위치 표시해 줄까?
> 표시해 줘 [mark] = 화면에 표시했어.
> 네가 와 [come] = 알았어. 내가 갈게.
#say.again.factory
멈춘 기계 중엔 {what:이} 제일 많아. {n}대야.
{what} {n}대가 일을 안 하고 있어.
제일 눈에 띄는 건 멈춰 있는 {what} {n}대야.
멈춰 있는 {what} {n}대부터 보는 게 좋겠어.
{what} {n}대가 재료를 기다리는 것 같아.
{what} {n}대가 왜 멈췄는지는 더 봐야겠어.
다시 봐도 {what} {n}대가 멈춰 있어.
#say.again.power
다시 봤어. 지금은 {n}%야.
전기 말이지? 지금 {n}%야.
제일 큰 전력망은 {n}%야. 따로 떨어진 데도 있어?
> 따로 있어 = 거긴 좀 다를 거야.
> 하나로 이었어 = 그럼 이게 전부네.
필요한 전기의 {n}% 정도가 들어오고 있어.
전기는 지금 {n}%야. 계속 오르락내리락해.
방금 전력을 확인했어. {n}%야.
#say.again.progress
진행 상황을 다시 봤어. {n}%야.
아직 안 끝났어. {n}%쯤 했어.
{n}%까지 했어. 목표를 바꾸고 싶어?
> 목표 볼래 [goal] = 여기서 바꾸면 돼.
> 그대로 해 [work] = 그래. 계속할게.
{n}%야. 시간이 얼마나 남았는지는 나도 몰라.
{n}%야. 동료 창에서도 볼 수 있어.
대충 {n}%쯤이야. 딱 맞지는 않을 거야.
재촉 안 해도 하고 있어. {n}%야.
#say.again.thanks
나도 고마워. 한 번은 말하고 싶었어.
고맙다는 말은 여러 번 들어도 좋네.
아까도 들었어. 그래도 고마워.
말은 잘 못 하지만 나도 고마워.
같이 하니까 나도 편해.
괜찮아. 나도 도움 많이 받았어.
#recall.take
아까 네 {item:을} 좀 가져다 썼어. 말은 해야 할 것 같아서.
아까 가져간 {item}, 너도 필요했어?
> 나도 필요해 [trade] = 남은 게 있는지 내 가방을 봐.
> 난 괜찮아 = 다행이네. 나한텐 꽤 급했거든.
그러고 보니 말을 안 했네. 아까 네 {item:을} 좀 썼어.
아까 네 공장에서 {item} 가져다 썼어. 고마워.
아까 네 {item:이} 없었으면 한참 찾아다녔을 거야.
아까 네 {item:을} 좀 꺼내 썼어. 같이 쓰니까 편하네.
아까 네 공장에서 가져온 {item:은} 잘 썼어.
#recall.box
아까 상자에 {item} 넣어 뒀어.
{item} 필요하면 상자를 봐. 아까 넣어 뒀어.
{item:은} 아까 상자로 옮겨 놨어.
내 상자 봤어? 아까 {item:을} 거기 넣어 뒀거든.
아까 상자에 넣은 {item:은} 너도 써도 돼.
{item:을} 상자에 넣었더니 가방이 좀 가벼워졌어.
#recall.skip
아까 보니까 {item:은} 더 안 늘려도 되겠더라.
네가 만든 {item:이} 충분해서 내 공장은 안 지었어.
네 {item} 공장이 있어서 내 건 안 지었어. 둘씩 지을 필요는 없잖아.
{item} 공장을 안 지은 덕분에 땅을 좀 아꼈어.
{item:은} 네가 만든 걸 같이 쓰기로 했어.
네 {item} 공장 덕을 보고 있어. 고마워.
아까 네 공장을 못 봤으면 똑같은 걸 또 지었겠다.
#recall.station
우리 물류탑끼리 드론이 오가니까 보기 좋더라.
네 물류탑이랑 내 물류탑이 서로 물건을 주고받더라.
아까 네 물류탑을 같이 썼어.
네 물류탑 덕분에 물건 나르기가 편해졌어.
물류탑을 같이 쓰니까 땅도 아끼고 좋네.
물류탑을 같이 쓰니까 벨트를 안 깔아도 되네.
#recall.repair
아까 {item:이} 빠져서 다시 놨어.
{item} 고치는 건 끝났어.
아까 {item} 다시 지은 거 봤어?
> 봤어 = 이제 전처럼 돌아갈 거야.
> 못 봤어 = 빠진 데가 있어서 다시 놨어.
고친 {item:이} 잘 돌아가나 나중에 봐야겠어.
{item:을} 고칠 재료가 있어서 다행이었어.
아까 다시 놓은 {item:은} 이제 안 없어지면 좋겠네.
#recall.power
아까 전기 모자랐던 거 기억나?
> 기억나 = 그때 기계가 다 느렸지.
> 못 봤어 = 한동안 전기가 많이 모자랐어.
아까 전기가 꽤 모자랐었지.
아까 전기가 돌아와서 한숨 돌렸어.
아까는 전기가 필요한 만큼의 70%도 안 나왔어.
전기가 또 모자라기 전에 발전기를 늘려야겠어.
발전기는 전기가 좀 남게 지어 두는 게 좋겠더라.
전기가 모자라면 발전소 연료부터 확인해야겠어.
아까 전력 떨어졌다가 돌아온 거 봤어?
> 보고 있었어 = 좀 조마조마했지.
> 몰랐어 = 모르고 지나갔으면 됐어.
#player.new
{item} 놨네. 어디에 쓰려고?
> 공장 늘리려고 = 좋지. 많을수록 좋아.
> 시험 삼아서 = 그래. 해 봐야 알지.
{item} 놓는 거 처음 보네.
{item:이네}. 이건 처음 보는 건물이다.
내 옆에 {item:이} 생겼네.
거기에 {item:을} 놓으려던 거구나.
네가 {item} 놓는 건 처음이네. 나도 구경할게.
#player.ten
{item:을} 벌써 열 개나 놨네.
{item} 열 개째네. 더 놓을 거야?
> 더 필요해 = 꽤 크게 짓네.
> 딱 열 개 = 딱 떨어지네.
{item} 열 개까진 손가락으로 셌어. 이제 못 세.
같은 것만 열 개째네.
방금 놓은 {item:이} 열 번째야.
{item:이} 열 개 모이니까 제법 공장 같네.
#player.hundred
네가 {item:을} 백 개나 놨어. 내가 본 것만.
지금 놓은 {item:이} 백 개째야.
{item} 세고 있었는데 벌써 백 개야.
{item:이} 백 개라니. 공장 한 구역은 되겠다.
이 근처에서만 {item:을} 백 개째 놨네.
{item} 백 개째네. 손 아프겠다.
#player.belts
벨트를 어디까지 이을 거야?
> 기계 있는 데까지 = 그럼 금방이네.
> 멀리까지 = 벨트 넉넉히 챙겨.
벨트 까는 거 빠르네. 물건이 못 따라오겠다.
벨트 까는 게 꽤 익숙해 보이네.
벨트만 스무 칸 넘게 깔았네.
벨트가 꽤 많이 들어가네.
벨트가 길어지네. 어디로 가는 건지 궁금하다.
#player.row
반듯하네. 자 대고 놓는 줄 알았어.
이 줄은 어디까지 놓을 거야?
> 여기가 끝 = 깔끔하네.
> 아직 멀어 = 그럼 꽤 길어지겠네.
똑같은 간격으로 놓네. 다음 자리가 어딘지 알겠다.
간격이 딱 맞네.
한 줄로 쭉 놓는구나.
줄 맞춰 놓으니까 보기 좋네.
#player.generator
마침 전기가 좀 모자랐는데 잘됐네.
그 발전기가 돌면 전기가 좀 나아지겠네.
전기 모자란 거 보고 짓는 거야?
> 보고 놓았어 = 고마워. 안 그래도 모자랐거든.
> 우연이야 = 그럼 운이 좋았네.
전기가 필요할 때 딱 {item:을} 놓네.
발전기 놨네. 이제 좀 살겠다.
전기 모자란 거 알고 있었구나.
#player.box
그 상자엔 뭐 넣을 거야?
> 재료 넣으려고 = 그래. 모아 두면 편하지.
> 가방 비울 거야 = 나도 늘 가방이 모자라.
물건 넣을 데가 늘었네.
거기 남는 재료 넣어 주면 나도 좀 쓸게.
상자는 많아도 늘 모자라더라.
상자네. 금방 차겠지.
그 상자에 뭐가 들어갈지 궁금하네.
#player.upgrade
{item:으로} 바꿨구나.
{item:으로} 올렸네. 더 빨라지겠다.
옆에 있는 것도 다 바꿀 거야?
> 전부 바꿀래 = 그럼 재료가 꽤 들겠네.
> 하나만 = 급한 데부터 하는 거지.
더 좋은 걸로 바꿨네.
하나씩 좋은 걸로 바꾸는구나.
새걸로 바꾸니까 좀 달라 보이네.
#player.clear
건물을 스무 개 넘게 치웠네.
짓는 건 오래 걸리는데 부수는 건 금방이네.
{n}개나 치웠네. 자리가 꽤 나겠어.
많이 치웠네. 새로 지으려고?
> 다시 지을래 = 이번엔 더 잘 나오겠지.
> 빈 땅이 필요해 = 그래. 땅이 있어야 뭘 짓지.
여기 넓어졌네. 시원하다.
#player.mine
손으로 직접 캐네.
급하면 손으로 캐는 게 빠르지.
너도 가끔 손으로 캐는구나.
뭐 캐고 있어?
> 광석 = 조금이면 손으로도 되지.
> 땔감 = 연료 떨어졌구나.
힘들면 채굴기 하나 놔.
손으로 캐는 걸 보니 급하게 필요한가 보네.
#player.forge
손으로 만들 게 꽤 밀렸네.
손으로 만드는 게 많네. 조립기한테 시켜도 되는데.
그거 다 만들려면 좀 걸리겠네. 그동안 뭐 할 거야?
> 자리 보려고 = 좋네. 시간 아끼겠다.
> 그냥 기다려 = 그래. 좀 쉬어.
가방 안에 공장을 하나 차렸네.
손으로 다 만들려면 한참 걸리겠다.
#player.hover
거기 떠서 뭐 보고 있어?
> 공장 전체 = 위에서 보면 한눈에 들어오지.
> 너 찾고 있어 [mark] = 나 여기 있어. 표시했어.
위에서 보면 공장이 다르게 보이지.
거기서는 공장이 다 보이겠다.
계속 떠 있으면 연료 닳아.
머리 위에 뭐가 있나 했더니 너였네.
#player.watch
나 짓는 거 구경해?
> 보고 있어 = 금방 끝나. 좀만 기다려.
> 지나가는 길이야 = 그래. 잘 가.
여긴 내가 짓고 있어.
드론이 다 지을 때까지 좀 기다려야 해.
공장 지어지는 거 보는 것도 재밌지.
다 지으려면 조금 더 걸려.
구경해도 돼. 부딪히지만 마.
#player.still
뭐 기다리는 거 있어?
> 제작 끝나길 = 그래. 나도 가끔 그래.
> 너 기다려 [come] = 그래? 지금 갈게.
> 그냥 쉬어 = 그래. 좀 쉬어.
서 있는 것도 쉬는 거지.
가만히 있네. 생각할 게 많나 봐.
가만히 서 있어도 공장은 돌아가.
한참 서 있네. 자리 비웠나.
안 움직이네. 화장실 갔나.
#player.moves
다시 움직이네.
이제 어디 가?
> 같이 가자 [follow] = 응. 뒤에서 따라갈게.
> 아직 몰라 = 그래. 걷다 보면 생각나겠지.
이제 다시 가는구나.
발소리가 들려서 봤더니 너였네.
돌아왔네. 잠깐 조용했어.
#player.full
네 가방이 꽉 찼네.
> 짐 좀 보자 [trade] = 내 가방에 자리 있으면 좀 넣어.
> 내가 정리할게 = 그래. 안 쓰는 건 상자에 넣어 둬.
네 가방엔 더는 안 들어가겠다.
네 가방에 한 칸도 안 남았네.
네 가방이 꽉 찼네. 상자 하나 놓고 좀 덜어 내.
네 가방이 꽉 차서 뭘 줘도 못 받겠네.
#coop.same
우리 둘 다 같은 걸 지었네.
나도 방금 같은 거 지었는데.
거의 동시에 똑같은 걸 지었네.
너도 {item:이야}? 나도 방금 놨어.
{item}, 따라 지은 거 아니야. 나도 필요했어.
통했네. 나도 방금 {item} 지었어.
#sky.night
벌써 한밤중이네.
밤에도 할 일은 똑같아.
공장 불빛 때문에 여긴 낮 같네.
오늘도 야간 작업이네.
해 진 지 한참 됐는데 아직 일하네.
공장 소리만 들으면 낮인지 밤인지 모르겠네.
#sky.dawn
해 뜬다. 여긴 아침이야.
이제 밝아서 잘 보이네.
해가 다시 떴네. 행성이 한 바퀴 돌았구나.
또 아침이야. 여긴 하루가 참 빨리 가네.
밤새 일했더니 아침이네.
#sky.dusk
여긴 방금 해 졌어.
해가 넘어갔어. 이제 밤이야.
이제 공장 불빛만 보이겠네.
오늘 햇빛은 여기까지야.
해 지는 거 순식간이네.
#work.room
공장 지을 자리가 잘 안 나오네.
공장 지을 자리 찾는 게 오래 걸리네.
땅이 이렇게 부족할 줄은 몰랐어.
지을 데를 찾느라 땅만 보고 있어.
넓어 보이는데 막상 지으려면 꼭 뭐가 걸려.
아직 공장 지을 자리를 못 찾았어.
공장 지을 다른 자리도 찾아보는 중이야.
지금은 재료보다 지을 땅이 급해.
#work.detour
앞이 막혀서 조금 돌아갈게.
길이 막혀서 똑바로는 못 가겠네.
건물을 피해서 가느라 길이 좀 멀어졌어.
길이 막혔네. 저쪽으로 돌아서 갈게.
돌아가는 중이야. 가까운 길이 꼭 빠른 건 아니네.
옆으로 좀 돌아가는 중이야.
가까워 보였는데 건물이 길을 막고 있네.
#work.box
상자가 꽉 차서 물건을 못 넣고 있어.
물건 넣을 상자가 꽉 찼어. 한 칸만 비면 되는데.
상자가 비어야 물건을 넣을 수 있어.
상자 비기를 기다린 지 좀 됐어.
물건 넣을 상자가 모자라네. 하나 더 있으면 좋겠다.
상자가 꽉 찼어. 꺼내 쓸 거 있어?
> 내가 꺼낼게 = 고마워. 그럼 나도 넣을 수 있어.
> 쓸 게 없어 = 그래. 좀 더 기다려 볼게.
가방을 비워야 하는데 상자도 꽉 찼어.
#work.wait
아직도 {item:이} 모자라.
{item:이} 없으면 다음 일을 못 해.
{item:이} 오는 데 시간이 좀 걸리네.
{item} 생기면 나도 좀 줘.
> 조금 있어 [give] = 고마워. 잘 쓸게.
> 구해 볼게 = 고마워. 생기면 동료 창에서 주면 돼.
> 나도 없어 [later] = 알았어. 그 얘기는 미뤄 둘게.
{item:을} 아직 필요한 만큼 못 모았어.
{item} 좀 나눠 주면 금방 끝날 텐데.
> 나눠 줄게 [give] = 고마워. 바로 쓸게.
> 좀 기다려 [later] = 그래. 기다릴게.
하도 기다려서 {item} 꿈까지 꾸겠어.
{item:이} 들어오면 바로 시작할게.
{item} 기다린 지 십 분 됐어.
> 지금 줄게 [give] = 고마워. 잘 받을게.
> 나중에 [later] = 그래. 더 기다려 볼게.
#work.stopped
{item} {n}대가 한꺼번에 멈췄어.
멈춘 {item:이} 꽤 많아.
{item} {n}대가 안 돌아. 이유는 아직 못 찾았어.
{item:이} 열 대 넘게 멈췄어.
멈춘 {item:이} 한두 대가 아니야.
{item} {n}대가 멈췄던데, 일부러 그런 거야?
> 일부러 멈췄어 = 그럼 됐어.
> 아니 = 그럼 재료랑 전기를 확인해 봐.
{item} {n}대가 멈췄어. 전기부터 확인해 봐.
{item:이} 멈췄어. 만든 게 안 빠져서 그런 걸지도 몰라.
{item} {n}대가 놀고 있어. 재료가 안 오나 봐.
#work.clear
아까 멈췄던 기계들이 다시 돌아가.
멈춰 있던 기계가 이제 없네. 다행이야.
지금은 다 돌아가. 또 멈출지는 모르지만.
멈춘 기계가 이제 한 대도 없어.
기계가 다 살아났네. 한숨 돌렸다.
#power.long
전기가 계속 필요한 만큼의 반도 안 나와.
전기가 모자란 지 한참 됐어. 발전기 좀 더 지을까?
> 내가 볼게 [later] = 그래. 맡길게.
> 발전기 지어 줘 [power] = 알았어. 더 지을게.
한참 지났는데 전기가 아직 절반도 안 돼.
전기가 모자라서 공장이 다 느려.
발전기를 더 짓든가 기계를 줄이든가 해야겠어.
전기가 좀처럼 안 돌아와.
전기가 이래서는 공장이 제 속도를 못 내.
발전소에 연료가 떨어졌나 한번 봐야겠어.
#enemy.long
아직 공격이 안 끝났어.
적이 안 물러가네. 이번엔 오래 걸리겠어.
끝난 줄 알았는데 아직도 공격하고 있어.
전투가 길어지네.
한참 지났는데 적이 계속 와.
#tech.long
이번 연구는 오래 걸리네.
아직도 같은 연구를 하고 있어.
이 연구는 생각보다 시간이 많이 드네.
연구가 오래 걸리네. 다른 걸 먼저 할까?
> 연구 바꿀래 [tech] = 여기서 순서를 바꾸면 돼.
> 그대로 두자 = 그래. 끝까지 해 보자.
연구가 느리면 큐브가 모자란 걸지도 몰라.
같은 연구를 하도 오래 봐서 이름을 외웠어.
연구가 끝날 때까지 다른 일이나 하자.
십 분째 같은 연구야.
#idle.midnight
자정이 넘었네.
방금 날짜가 바뀌었어.
아까 지은 공장이 이제 어제 지은 공장이네.
벌써 하루가 지났네.
0시야. 새 하루네.
내일 하려던 일이 이제 오늘 할 일이 됐네.
자정이야. 슬슬 졸리겠다.
#idle.four
네 시간 넘게 했네. 짧은 시간은 아니야.
우리 네 시간 넘게 하고 있어.
시계 보고 놀랐어. 벌써 네 시간이야.
이러다 하루 종일 하겠다.
이 정도 했으면 물이라도 마시고 와.
네 시간이면 밖은 해가 졌을지도 몰라.
같이 한 지 네 시간이 넘었어.
#idle.quiet
우리 마지막에 무슨 얘기 했더라.
무전 들려?
> 잘 들려 = 다행이네. 고장 난 줄 알았어.
> 좀 조용히 [quiet] = 그래. 말 좀 줄일게.
한참 말 안 해도 어색하진 않네.
조용하니까 시간 가는 줄 모르겠네.
무슨 말을 할까 하다가 10분이 지났어.
아, 아. 무전 잘 되나 시험해 봤어.
둘 다 말이 없네.
한참 조용해서 한번 불러 봤어.
둘 다 말이 없어도 일은 잘되네.
#idle.calm
여긴 바람이 없어.
바람이 없으니 먼지 하나 안 날리네.
여기에 풍력 발전기를 지으면 그냥 장식이겠다.
바람 소리가 하나도 안 나.
바람이 없어서 풍력 발전은 안 되겠네.
풍력 말고 태양 전지를 써야겠어.
너무 조용해서 멀리 있는 발소리도 들리겠다.
#idle.gale
바람이 꽤 세네.
바람이 세서 풍력 발전하기 좋은 데야.
바람 소리가 기계 소리보다 크네.
여기 풍력 발전기는 쉴 틈이 없겠다.
가만히 서 있어도 바람에 밀릴 것 같아.
다른 건 몰라도 바람은 넉넉하네.
여기선 풍력만 써도 연료를 꽤 아끼겠다.
이 바람을 다른 행성에도 좀 나눠 주면 좋겠다.
#idle.rest
이제 다시 일할까?
> 일하러 가 [work] = 그래. 다시 할게.
> 좀 더 쉬어 [rest] = 그래. 좀 더 쉴게.
아무것도 안 하는 중이야.
가끔은 이렇게 가만히 서 있는 것도 좋네.
쉬는 것도 오래 하면 일이네.
난 좀 쉬고 있어.
일을 안 하니까 이제 경치가 보이네.
좀 더 쉬어도 돼?
> 응, 쉬어 [rest] = 고마워. 좀 더 쉴게.
> 이제 일해 [work] = 알았어. 다시 할게.
쉬는 김에 내 가방 볼래?
> 뭐 들었어 [trade] = 여기 다 있어. 필요하면 가져가.
> 그냥 쉬자 [rest] = 그래. 그냥 쉬자.
쉬니까 시간이 더 빨리 가네.
#idle.close
나 바로 옆에 있어.
조금만 더 오면 부딪히겠다.
이렇게 가까우면 무전은 필요 없겠네.
나 보여?
> 잘 보여 = 그럼 됐어.
> 어디야 [mark] = 바로 옆이야. 표시해 둘게.
나한테 볼일 있어?
> 물건 좀 [trade] = 그래. 필요한 거 가져가.
> 잠깐 따라와 [follow] = 그래. 따라갈게.
> 그냥 지나가 = 그래. 가던 길 가.
가까이서 보니까 너 꽤 크네.
#idle.complete
맡은 일이 끝나니까 한가하네.
이제 뭐 할지 정했어?
> 다음 목표 보자 [goal] = 여기서 골라 줘.
> 따라와 [follow] = 그래. 따라갈게.
> 아직 몰라 = 천천히 정해.
내 일은 끝났어. 넌 어때?
> 나도 끝났어 = 그럼 둘 다 쉬자.
> 아직 바빠 [quiet] = 그래. 말 좀 줄일게.
일도 끝났으니 좀 둘러봐야겠다.
다음 일은 천천히 정해도 돼.
부탁한 일은 다 했으니까 신경 안 써도 돼.
생각보다 오래 걸렸네. 그래도 끝났어.
다음 일 정할 때까지 좀 쉴게.
일 하나가 끝나면 꼭 할 일이 또 생각나더라.
오늘 내 몫은 여기까지야.
#made.100
{item:을} 백 개 만들었어.
{item} 만든 게 백 개를 채웠네.
지금까지 만든 {item:이} 백 개야.
지금까지 만든 {item:이} 이제 세 자리 수야.
방금 나온 게 백 번째 {item:이야}.
#made.1000
{item} 천 개를 만들었네.
{item} 천 개라니. 처음엔 하나도 힘들었는데.
{item:이} 천 개를 넘었어. 숫자에 쉼표가 붙네.
벌써 {item} 천 개째야.
지금까지 만든 {item:이} 천 개를 넘었어.
{item} 공장이 열심히 했네. 천 개야.
#made.10000
{item:을} 만 개 만들었어.
{item} 만 개라니. 다 어디에 썼는지 모르겠네.
{item:은} 이제 만 단위로 세야겠네.
지금까지 나온 {item:이} 만 개네.
{item:을} 안 쓰고 다 모았으면 만 개야.
하나씩 만들던 {item:이} 만 개가 됐어.
지금까지 만든 {item:이} 만 개야.
#sphere.5
스피어를 5% 지었어.
스피어 5%야. 아직 빈 데가 훨씬 많아.
별 둘레에 뭐가 조금씩 보여. 스피어 5%야.
스피어 5%야. 스무 조각 중에 하나 채운 셈이네.
스피어가 벌써 5%네. 아직 시작이지만.
#sphere.15
스피어 15%야.
스피어를 15%까지 지었어.
스피어 15%면 모양이 좀 보이겠다.
스피어는 이제 85% 남았어.
스피어 15%야. 재료가 엄청 들어가네.
#sphere.20
스피어 20%야. 설계 좀 볼까?
> 설계 열어 줘 [sphere] = 아직 빈 데가 여기 보여.
> 아직 괜찮아 = 그래. 나중에 보자.
스피어는 이제 80% 남았어.
스피어 20%면 하늘에서 좀 티가 나겠네.
스피어 20%야. 5분의 1 지었네.
스피어 20%야. 이만큼 네 번 더 하면 돼.
#sphere.30
스피어 30%까지 왔어.
스피어 30%야. 생각한 모양대로 되고 있어?
> 생각한 대로야 = 다행이네.
> 다시 볼래 [sphere] = 설계 화면 열었어.
스피어 공사가 30% 됐어. 아직 할 일이 많네.
스피어를 30%나 지었네.
스피어 30%야. 3분의 1이 코앞이네.
#sphere.40
스피어 40%야. 절반이 얼마 안 남았어.
스피어 40%야. 로켓 쏘는 소리도 이제 익숙해.
스피어 40%라니. 로켓을 참 많이도 쐈네.
스피어가 40%까지 찼어.
스피어를 40%까지 지었어. 순조롭네.
#sphere.60
스피어가 60%까지 됐어.
스피어는 이제 40%만 더 지으면 돼.
스피어 60%야. 빈 데가 많이 줄었어.
스피어 60%야. 큰 고비는 넘겼네.
스피어 60%야. 이제 끝이 더 가까워.
#sphere.70
스피어 70% 채웠어.
스피어 나머지는 30%야.
스피어 70%면 이제 끝이 좀 보이네.
스피어 70%네.
스피어 70%까지 왔어. 여기까지 올린 재료도 꽤 되겠네.
#sphere.80
스피어는 이제 80%야.
스피어는 이제 20% 남았어.
스피어 80%야. 로켓을 참 오래도 쐈네.
스피어 80% 지었어. 이제 끝이 보이네.
스피어 80%야. 빈 데가 얼마 안 남았어.
#sphere.95
스피어 95% 됐어.
스피어는 마지막 5%만 남았네.
스피어에 빈 데가 거의 없어. 95%야.
스피어 95%야. 조금만 더 하면 끝이야.
스피어 95%야. 언제 끝날지는 아직 모르겠어.
#sphere.99
스피어 99%야.
스피어는 이제 1% 남았어.
스피어 99%야. 원래 마지막 1%가 제일 길더라.
스피어가 거의 다 됐어. 99%야.
스피어 99%야. 다 지으면 어떻게 보일지 궁금하네.
#visit.open
필요한 거 있으면 꺼내 써도 돼.
내가 놓은 {item:이야}. 뭐 찾고 있어?
> 재료 좀 = 그래. 필요한 만큼 가져가.
> 네 가방도 볼래 [trade] = 이게 내가 가진 거야. 필요하면 가져가.
> 구경하러 왔어 = 그래. 별건 없을 거야.
{item:은} 내가 지은 거야. 안에 든 건 같이 써도 돼.
내 {item} 보는 거야? 남는 건 가져가도 돼.
거기 있는 거 편하게 써. 내가 지은 거야.
#visit.less
{item:이} {n}개 줄었네. 필요하면 더 써.
보는 사이에 {item:이} {n}개 빠졌네.
{item} {n}개 썼네. 괜찮아. 또 만들면 돼.
{item} {n}개 빠졌네. 쓰라고 둔 거니까 괜찮아.
{item} {n}개 줄었네. 내 건 신경 안 써도 돼.
{item} {n}개가 필요했구나. 잘 써.
#visit.more
{item:이} {n}개 늘었네. 네가 넣었나 보다.
{item:이} {n}개 더 생겼네. 같이 쓰면 되겠다.
보는 사이에 {item} {n}개가 들어왔네.
{item} {n}개가 더 들어 있네. 네가 넣었으면 고마워.
{item:이} {n}개 늘었어. 이제 좀 넉넉하네.
#shared.link
내 공장에 {item} 연결했네. 편하게 써.
방금 {item} 놓은 거 봤어. 내 공장이랑 이어졌네.
{item} 하나로 네 공장이랑 내 공장이 이어졌네.
내가 지은 데다 연결했구나. 써도 돼.
내 기계에 {item} 붙인 거 봤어. 그대로 둘게.
내 공장에서 뭐 가져가려고? {item} 놨길래.
#shared.cube
네가 {item:을} 넣어 줘서 연구소가 다시 돌아가.
{item} 넣어 줬네. 연구가 다시 시작됐어.
{item} 넣어 줘서 고마워. 연구소가 멈춰 있었거든.
{item} 채워 준 연구소가 다시 일하네.
멈췄던 연구소가 {item} 받더니 다시 돌더라. 봤어?
> 넣고 바로 갔어 = 그랬구나. 바로 다시 돌았어.
> 다시 도는 거 봤어 = 그래. 넣자마자 돌더라.
{item:이} 떨어져서 연구가 멈췄었는데, 덕분에 다시 해.
#shared.away
{planet}에서 너를 보네. 반갑다.
{planet}까지 같이 오니까 무전이 필요 없네.
다른 행성에 둘이 같이 와 있네.
둘 다 여기까지 왔네. 이제 뭐 할까?
> 같이 걷자 [follow] = 그래. 뒤따라갈게.
> 내 쪽으로 와 [come] = 알았어. 지금 갈게.
> 각자 보자 = 그래. 난 하던 일 할게.
여기 {planet:이야}. 먼 데까지 왔네.
다른 행성에서 만나니까 기분이 좀 다르네.
이 먼 데까지 왔는데 아는 사람이 있네.
#shared.outpost
{planet}에 내가 지은 {item:이} 있어. 써도 돼.
{planet}에 {item} 보이면 내가 지은 거야.
{planet}에는 내가 먼저 지어 둔 게 있어. 편하게 써.
{planet}엔 내가 {item:을} 지어 뒀어. 둘러봐.
{planet}까지 갔네. 거기 {item:은} 내가 지은 거야.
{planet}에 내 {item:이} 있는데, 쓸 일 있어?
> 좀 쓸게 = 그래. 편하게 써.
> 보기만 할게 = 그래. 구경하고 가.
{planet}에 {item} 지으러 나도 갔었어. 필요하면 써.
#shared.power
네가 {item:을} 놔 줘서 전기가 다시 충분해졌어.
네 {item} 덕분에 이제 전기가 안 모자라. 고마워.
전기가 모자랐는데 네 {item} 덕분에 해결됐어.
발전기 늘려 줘서 기계가 다시 제 속도로 돌아.
{item} 놓은 뒤로 전기 걱정이 없네.
전기가 돌아왔어. 네가 발전기 지어 준 덕이야.
#recall.give
아까 준 {item:은} 벌써 다 썼어. 고마웠어.
네가 준 {item} 다 썼어. 금방 없어지네.
아까 {item} 고마웠어. 남은 건 {what}.
네가 준 {item} 잘 썼어. 남은 건 {what}.
아까 {item} 나눠 줘서 고마워. 잘 썼어.
네가 준 {item} 덕분에 오래 안 기다렸어.
#meet.days
저장한 지 {n}일 만이네. 잘 지냈어?
> 바빴어 = 그래. 시간 날 때 하면 되지.
> 잘 지냈어 = 다행이네. 여긴 그대로야.
{n}일 만이네. 어디까지 했더라.
{n}일 만에 이어서 하네. 공장은 그대로 있어.
마지막으로 저장한 게 {n}일 전이네. 오랜만이야.
{n}일 만이네. 공장이 좀 낯설겠다.
안녕. {n}일 만에 보네.
{n}일이나 지났네. 공장부터 한번 둘러봐.
#session.save
저장했네.
저장 잘 됐어. 다음엔 여기서 시작하면 돼.
여기까지 저장됐네.
저장도 했는데 좀 쉴까?
> 좀 쉬어 [rest] = 그래. 좀 쉴게.
> 이어서 해 [work] = 그래. 계속할게.
저장했으니까 이제 마음 놓고 해도 되겠다.
저장된 거 봤어. 까먹기 쉬운데 다행이네.
#session.resume
한참 멈춰 있었네. 이제 다시 시작이구나.
다시 시작이네. 꽤 쉬었어.
잠깐 멈춘 줄 알았는데 5분 넘게 지났네.
이제 다시 움직이네. 나도 같이 멈춰 있었어.
좀 쉬고 왔어? 여긴 멈춰 있었어.
> 좀 쉬었어 = 잘했어. 나도 덕분에 쉬었네.
> 다른 일 했어 = 그랬구나. 여긴 그대로야.
오래 멈춰 있었네. 그동안 달라진 건 없어.
돌아왔네. 멈춰 둔 덕에 공장은 그대로야.
#capacity.grid
우리 발전소가 이제 {what}까지 낼 수 있어.
발전기를 다 돌리면 {what}까지 나와.
발전 용량이 {what:을} 넘었어.
발전 용량이 {what}까지 올라왔어.
발전 용량이 {what:이야}. 발전기를 꽤 많이 지었네.
이제 전기를 {what}까지 만들 수 있어. 공장이 많이 컸네.
#capacity.cubes
큐브 여섯 종류가 전부 분당 60개씩 나와.
하얀색 큐브까지 전부 분당 60개를 넘겼어.
방금 1분 동안 큐브가 색깔마다 60개 넘게 나왔어.
큐브를 색깔마다 1초에 하나씩 만드는 셈이야.
큐브 여섯 종류가 다 분당 60개네. 연구가 빨라지겠다.
#calendar.end
올해 마지막 날이네.
내일이면 이 공장도 작년에 지은 공장이 되네.
오늘이 올해 마지막 날이야. 한 해가 빨리 갔네.
올해 마지막 날을 여기서 보내네.
올해도 오늘로 끝이네.
올해 못 끝낸 건 내년에 하면 되지.
올해 기억에 남는 공장 있어?
> 처음 지은 거 = 처음 지은 건 잘 안 잊히지.
> 지금 짓는 거 = 그럼 잘 지어야겠네.
오늘 시작한 공사는 내년에 끝날지도 모르겠네.
#calendar.chocolate
밸런타인데이네. 초콜릿 만드는 법은 나도 몰라.
밸런타인데이네. 여기서 초콜릿이랑 제일 닮은 건 석탄이야.
밸런타인데이라 초콜릿을 주고 싶은데, 가진 게 광석뿐이야.
초콜릿 배달하는 드론이 있으면 오늘 바쁘겠네.
밸런타인데이라 그런가. 철 주괴가 판 초콜릿처럼 보여.
2월 14일이네. 단 거 먹었어?
> 초콜릿 먹었어 = 좋겠다. 여긴 석탄밖에 없는데.
> 아니 = 나도 못 먹었어. 똑같네.
#calendar.april
만우절이네. 그래도 전기 얘기는 장난 안 칠게.
공장 다 지었다고 하려다 말았어. 만우절이라 안 믿을 테니까.
내 가방에 빈칸이 백 개야. 만우절이라 해 본 말이야.
석탄으로 다이아몬드를 만들 수 있어. 만우절 농담 아니야.
만우절이라도 벨트 방향 바꾸는 장난은 하지 마.
만우절이네. 난 농담해도 티가 안 나서 문제야.
오늘 만우절이잖아. 오늘 계획은 진짜지?
> 진짜야 = 그럼 믿을게.
> 계획 없어 = 그건 진짜 같네.
#calendar.children
어린이날이네. 이 공장도 커다란 장난감 같아.
어린이날 선물로는 로켓이 제일이지.
어린이날이네. 기차놀이 대신 벨트나 깔아야겠다.
오늘 5월 5일이야. 노는 날이네.
어린이날 선물로 행성 하나는 너무 큰가.
어린이날이잖아. 오늘은 일 말고 놀아도 돼.
어린이날이니까 블록 놀이 하듯 지어 봐.
#calendar.hangul
오늘 한글날이네.
한글날이네. 벨트로 글자 하나 써 보면 재밌겠다.
한글날이네. 행성 이름을 우리말로 바꿔도 좋겠다.
한글날이야. 제일 좋아하는 낱말 있어?
> 별 = 나도 좋아해. 여긴 별이 많아서 다행이야.
> 바다 = 좋은 말이네. 공장 짓기엔 별로지만.
> 공장 = 너답네.
한글날이네. 오늘은 맞춤법 좀 신경 써야겠다.
오늘 한글날이야. 세종대왕 덕분에 이렇게 말하네.
#calendar.halloween
핼러윈이네. 호박은 없고 광석만 있어.
핼러윈이네.
핼러윈인데 난 분장 안 해도 되지? 이미 로봇이잖아.
핼러윈이라 그런지 상자 열 때 조금 떨려.
핼러윈이네. 유령이 나와도 벨트는 돌아가겠지.
핼러윈이네. 사탕은 없으니까 장난도 안 칠게.
핼러윈인데 호박은 없네. 둥근 건 행성뿐이야.
#calendar.sticks
11월 11일이네. 막대 과자 먹는 날이야.
11월 11일이네. 테슬라 타워 네 개를 세워 둔 것 같아.
11월 11일이네. 막대 과자랑 닮은 건 연료봉뿐이야.
오늘 날짜는 쓰기 쉽네. 1만 네 번이야.
막대 과자 먹는 날이래. 메카는 먹을 수가 없네.
11월 11일이네. 벨트를 네 줄로 깔면 딱이겠다.
#calendar.month
오늘부터 새 달이네.
벌써 1일이야. 한 달이 금방 갔네.
달력 넘길 날이네. 오늘 1일이야.
이번 달 첫날이야. 새로 지을 거 있어?
> 공장 하나 [goal] = 여기서 골라 줘.
> 스피어 [sphere] = 설계 화면 열었어.
> 아직 없어 = 그래. 천천히 정해.
새 달이네. 이번 달도 잘 부탁해.
이번 달에도 별 볼 일은 많겠네. 별은 늘 보이니까.
#me.joke
재밌는 얘기 해 봐.
농담 하나 해 줄래?
뭐 웃긴 일 없어?
재밌는 얘기 없어?
심심한데 얘기 좀 해 줘.
뭐 재밌는 거 생각난 거 있어?
나 좀 웃겨 봐.
아는 농담 있어?
#me.time
우리 얼마나 했지?
여기서 몇 시간이나 보냈어?
플레이 시간 좀 알려 줘.
시작한 지 얼마나 됐어?
지금까지 몇 시간 했어?
우리 언제부터 같이 했더라?
우리 오래 했나?
이번엔 얼마나 같이 했지?
#me.help
나는 뭐 하면 돼?
내가 할 만한 거 있어?
내가 어디부터 손보면 돼?
지금 뭐부터 하면 좋겠어?
지금 제일 급한 게 뭐야?
뭐 도와줄까?
지금 필요한 거 있어?
#say.time
지금까지 {what} 했어. 그중에 이번에 같이 한 건 {item:이야}.
다 해서 {what:이야}. 이번엔 {item}째 같이 하고 있고.
모두 {what:이야}. 멈춰 둔 시간은 뺐어.
이번에 같이 한 건 {item}, 전부 합치면 {what:이야}.
여태 {what} 했네. 이번에 같이 한 건 {item:이고}.
여기서 {what:을} 보냈어. 이번에 둘이서는 {item:이야}.
전체 플레이 시간은 {what:이야}. 이번엔 {item} 같이 했어.
다 합쳐서 {what:이야}. 그중에 뭐가 제일 기억나?
> 첫 비행 = 처음 날 때가 제일 좋지.
> 공장 지은 거 = 하긴, 거의 다 그 시간이었지.
#say.help.power
발전기 좀 더 놓아 줄래? 전력이 {n}%야.
> 내가 할게 = 고마워. 부탁할게.
> 네가 해 줘 [power] = 알았어. 발전기부터 지을게.
> 나중에 [later] = 응. 다음에 얘기하자.
전력이 {n}%밖에 안 돼. 발전기를 더 지어 주면 좋겠어.
전기가 모자라. 발전기부터 늘려 줘.
> 내가 늘릴게 = 고마워. 훨씬 나아질 거야.
> 네가 지어 줘 [power] = 알았어. 지을 자리부터 찾아볼게.
> 일단 보류 [later] = 그래. 당분간 안 물을게.
지금 제일 급한 건 전기야. {n}%밖에 안 나와.
전기가 모자란데, 발전기 하나만 더 지어 줄래?
> 내가 놓을게 = 고마워. 전력망에 꼭 이어 줘.
> 너한테 맡길게 [power] = 알았어. 내가 지을게.
> 지금은 안 돼 [later] = 알았어. 나중에 다시 얘기하자.
필요한 전기의 {n}%밖에 안 나와. 발전기가 더 있어야 해.
전기를 더 만들자. 발전기 좀 맡아 줄래?
> 맡을게 = 고마워. 그럼 난 하던 일 할게.
> 네가 맡아 [power] = 알았어. 내가 할게.
> 미뤄 두자 [later] = 그래. 한동안은 안 물어볼게.
공장을 더 키우려면 전기부터 늘려야 해.
> 내가 지을게 = 좋아. 부탁할게.
> 네가 늘려 [power] = 알았어. 자리부터 찾을게.
> 나중에 하자 [later] = 그래. 나중에 하자.
#say.help.item
{item} {n}개만 좀 구해 줄래?
> 여기 있어 [give] = 고마워. 잘 받을게.
> 구해 올게 = 고마워. 가까이 와서 동료 창에서 주면 돼.
> 지금은 못 해 [later] = 알았어. 그 얘기는 미뤄 둘게.
{item} 있으면 좀 줘. 기다리고 있거든.
> 지금 줄게 [give] = 고마워. 딱 필요했어.
> 짐부터 보자 [trade] = 그래. 여기서 주고받으면 돼.
> 좀 미루자 [later] = 응. 다음에 얘기하자.
{item} 남으면 나눠 줘. {n}개가 모자라.
> 좀 줄게 [give] = 고마워. 있는 만큼만 줘.
> 찾아볼게 = 고마워. 조금씩 줘도 돼.
> 나도 없어 [later] = 그래. 나도 더 찾아볼게.
지금 제일 필요한 건 {item:이야}. {n}개가 모자라.
근처에 {item} 있으면 좀 건네줘.
> 지금 가져가 [give] = 고마워. 잘 쓸게.
> 가방 열어 봐 [trade] = 그래. 여기서 내 쪽으로 옮겨 줘.
> 지금은 안 돼 [later] = 그래. 당분간 안 물을게.
{item} 구하는 걸 좀 도와주면 좋겠어.
네 {item} 좀 나눠 줄 수 있어?
> 가져가도 돼 [give] = 고마워. 필요한 만큼만 받을게.
> 구해 볼게 = 고마워. 생기면 줘.
> 여분이 없어 [later] = 그래. 괜찮아.
{item:을} 조금만 줘도 도움이 돼.
#say.help.queue
다음 연구 하나 골라 줄래?
> 내가 고를게 [tech] = 그래. 여기서 고르면 돼.
> 네가 정해 [pick] = 알았어. 내가 고를게.
> 나중에 [later] = 알았어. 나중에 다시 얘기하자.
연구 목록이 비었어. 뭐 하나 넣어 줘.
> 목록 보여 줘 [tech] = 연구 화면 열었어.
> 네가 넣어 [pick] = 알았어. 하나 골라 볼게.
> 일단 비워 둬 [later] = 그래. 한동안은 안 물어볼게.
지금 아무 연구도 안 하고 있어. 하나 골라 줘.
다음에 뭘 연구할지 정해 줘. 목록이 비었어.
> 직접 볼게 [tech] = 그래. 여기서 골라 줘.
> 네가 골라 [pick] = 알았어. 쓸 만한 걸로 고를게.
> 아직 몰라 [later] = 그래. 천천히 정해.
연구 목록이 비었어. 그것부터 채워 주면 좋겠어.
연구 화면에서 다음 연구를 골라 줘.
> 연구 창 열어 줘 [tech] = 응. 여기서 고르면 돼.
> 네가 맡아 [pick] = 알았어. 내가 정할게.
> 나중에 정할게 [later] = 알았어. 그 얘기는 미뤄 둘게.
연구하고 싶은 거 있으면 목록에 넣어 줘.
> 목록 볼게 [tech] = 그래. 여기 있어.
> 알아서 해 [pick] = 알았어. 내가 고를게.
> 나중에 볼게 [later] = 그래. 나중에 봐.
연구할 게 없어서 연구소가 놀고 있어. 하나 골라 줘.
#say.help.cube
연구에 쓸 {item:이} 모자라. 좀 구해 줘.
> 연구소에 넣을게 = 고마워. 연구소에 바로 넣어 주면 돼.
> 연구부터 볼래 [tech] = 그래. 지금 하는 연구가 여기 나와.
> 나중에 [later] = 응. 다음에 얘기하자.
{item} 공장 좀 봐 줄래? 연구에 쓸 게 모자라.
> 내가 볼게 = 고마워. 재료가 잘 들어가는지 봐 줘.
> 목표로 잡을래 [goal] = 좋아. 여기서 골라 줘.
> 지금은 어려워 [later] = 그래. 나중에 봐도 돼.
연구소에 {item:이} 모자라. 좀 넣어 줄래?
> 직접 넣을게 = 고마워. 그럼 연구가 계속될 거야.
> 연구 볼래 [tech] = 그래. 지금 하는 연구야.
> 다음에 [later] = 그래. 당분간 안 물을게.
남는 {item} 있으면 연구소에 넣어 줘.
{item:이} 연구소에 잘 안 와. 어디 막혔는지 봐 줄래?
> 길을 볼게 = 고마워. 벨트부터 보면 될 거야.
> 일단 미뤄 [later] = 그래. 나중에 봐도 돼.
{item} 공장이 잘 돌아가는지 확인해 줘.
> 생산부터 볼게 = 고마워. 멈춰 있으면 연구도 못 하거든.
> 목표 바꾸자 [goal] = 그래. 여기서 골라 줘.
> 나중에 보자 [later] = 그래. 나중에 보자.
#say.help.free
지금은 부탁할 거 없어. 하고 싶은 거 해.
급한 건 없어. 네가 하려던 거 해.
당장 급한 일은 없어. 좀 쉬어도 돼.
지금은 안 도와줘도 돼. 하던 거 계속해.
짓고 싶은 거 있으면 지금 지어. 난 괜찮아.
지금은 괜찮아. 우주 구경이라도 하고 와.
지금은 나 혼자 할 수 있어. 고마워.
난 급한 거 없어. 네 건설 도와줄까?
> 건설 같이 하자 [build] = 그래. 지을 수 있는 것부터 할게.
> 괜찮아 = 그래. 필요하면 불러.
급한 건 없어. 같이 좀 다닐까?
> 나 따라와 [follow] = 그래. 따라갈게.
> 잠깐 이리 와 [come] = 알았어. 지금 갈게.
> 혼자 볼래 = 그래. 필요하면 불러.
#hint.ghost
네 {item} 다 떨어졌나 봐. 지을 게 {n}개 남았는데.
{item:이} 없어서 드론이 못 짓고 있어.
{item} 지을 자리는 있는데, 네 가방에 {item:이} 없네.
가방에 {item:을} 채우면 남은 {n}개도 지어질 거야.
아직 안 지어진 {item:이} {n}개 있어. 가방에 없는 거야?
> 재료 구할게 = 그래. 가방에 넣으면 드론이 지을 거야.
> 목표 보자 [goal] = 여기서 만들 물건을 골라도 돼.
> 아직 놔둘래 = 그래. 급한 건 아니니까.
{item:이} 없어서 {n}개가 아직 안 지어졌어.
#hint.grid
저기 {item}에 전기가 안 들어와.
> 내가 할게 = 그래. 근처에 테슬라 타워를 세우면 돼.
> 그대로 둬 [later] = 알았어. 나중에 다시 얘기하자.
> 전기 이어 줘 [link] = 알았어. 타워를 세워서 이어 볼게.
근처 {item}에 전기가 안 닿아. 타워가 더 있어야겠어.
{item} 하나가 안 켜져. 전력망에 안 이어졌나 봐.
{item} 하나가 전력망에서 빠졌어. 내가 이어 줄까?
> 이어 줘 [link] = 알았어. 타워 세울게.
> 내가 볼게 = 그래. 가까이에 타워를 세우면 될 거야.
> 나중에 [later] = 그래. 한동안은 안 물어볼게.
{item:이} 전력망 밖에 있어서 안 돌아가.
전력망 밖에 {item:이} 하나 있던데, 일부러 둔 거야?
> 연결해 줘 [link] = 알았어. 내가 이을게.
> 아직 안 써 [later] = 그래. 그럼 놔둘게.
저 {item:은} 타워가 멀어서 전기를 못 받아.
> 네가 연결해 [link] = 알았어. 가까이에 타워 세울게.
> 직접 볼게 = 그래. 타워만 가까이 세우면 돼.
> 나중에 [later] = 그래. 나중에 해도 돼.
#hint.recipe
저 {item:은} 아직 제조법이 없네.
저 {item:은} 뭐 만들 거야? 아직 안 정해져 있던데.
> 지금 정할게 = 그래. 정하면 바로 돌아갈 거야.
> 나중에 쓸 거야 = 그래. 그럼 그냥 두면 되지.
{item} 하나가 놀고 있어. 뭘 만들지 안 정했더라.
저 {item}에 제조법을 정해 줘. 그래야 돌아가.
저 {item}에 제조법이 없어. 옆 기계랑 같으면 설정을 복사해.
{item:은} 재료가 와도 제조법이 없으면 안 돌아가.
저 {item:은} 제조법을 일부러 안 정한 거야?
> 예비야 = 그래. 쓸 때 정하면 되지.
> 바로 쓸 거야 = 그럼 제조법부터 골라.
저 {item:은} 할 일이 없네. 뭐라도 시켜 봐.
#hint.hydrogen
정제소가 멈췄어. 수소가 꽉 차서 그래.
수소를 빼 줘야 정제유도 다시 나와.
정제소 여러 대가 멈췄어. 수소가 안 빠지고 있어.
수소 담을 저장 탱크를 놓으면 정제소가 다시 돌 거야.
정제소에서 수소가 나갈 데가 없어. 그래서 다 멈췄어.
정제소가 수소 때문에 막혔어. 수소 쓸 데 있어?
> 벨트 더 놓을래 = 좋아. 그럼 다시 돌겠네.
> 직접 덜어낼게 = 그래. 근데 또 금방 찰 거야.
> 아직 없어 = 그럼 탱크에라도 담아 두는 게 좋겠어.
수소 필요하면 정제소에서 가져가. 지금 남아돌아.
정제소에 수소가 꽉 찼어. 화력 발전기에 넣어도 잘 타.
#hint.fuel
발전기 {n}대에 연료가 없어.
> 내가 채울게 = 고마워. 그럼 전기가 좀 낫겠네.
> 나중에 [later] = 알았어. 그 얘기는 미뤄 둘게.
> 연료 넣어 줘 [fuel] = 알았어. 내가 채울게.
발전기 {n}대가 꺼졌어. 연료가 안 오나 봐.
남는 연료 있어? 발전기 {n}대가 비었어.
> 직접 넣을게 = 고마워. 부탁할게.
> 아직 없어 [later] = 응. 다음에 얘기하자.
> 네가 넣어 줘 [fuel] = 알았어. 내가 넣을게.
연료가 없어서 멈춘 발전기가 {n}대야.
발전기 {n}대에 연료를 넣어 주면 전기가 늘 거야.
발전기는 있는데 땔 게 없네.
꺼진 발전기가 {n}대야. 내가 연료 채울까?
> 네가 채워 [fuel] = 알았어. 내가 채울게.
> 내가 넣을게 = 고마워. 그럼 맡길게.
> 일단 놔둬 [later] = 그래. 당분간 안 물을게.
#hint.station
{item}에 드론이 한 대도 없어. 전기는 들어오는데.
이 물류탑엔 드론이 없는데, 다른 데서 오게 할 거야?
> 다른 탑에서 와 = 그럼 됐어. 여긴 없어도 돼.
> 여기도 넣어 줘 [drones] = 알았어. 내가 넣을게.
> 일단 놔둬 [later] = 알았어. 나중에 다시 얘기하자.
드론을 안 넣으면 {item:은} 물건을 직접 못 보내.
물류탑에 드론이 한 대도 없네. 넣어 줄까?
> 드론 넣어 줘 [drones] = 알았어. 내가 넣을게.
> 내가 넣을게 = 그래. 넣으면 바로 날아다닐 거야.
> 필요 없어 [later] = 그래. 그럼 놔둘게.
물류탑은 지었는데 날아다닐 드론이 없네.
{item}에 화물 드론을 넣을까?
> 넣어 줘 [drones] = 알았어. 가져다 넣을게.
> 직접 할게 = 그래. 부탁할게.
> 나중에 [later] = 그래. 한동안은 안 물어볼게.
#hint.box
저 상자 꽉 찼어.
저 상자엔 더 안 들어가. 하나 더 놓아야겠어.
상자가 꽉 차서 들어오던 게 막혔어.
저 상자에서 좀 꺼내 써. 그래야 또 들어가지.
{item} 하나가 꽉 찼어. 모아 두는 거면 그냥 둬.
{what} 넣는 상자가 꽉 찼어. 더는 안 들어가.
상자에 빈칸이 없네. 위에 하나 더 쌓을 거야?
> 더 쌓을래 = 좋아. 땅도 안 들고.
> 내가 꺼낼게 = 그래. 그럼 또 들어갈 거야.
> 그대로 둘래 = 그래. 모아 두는 거구나.
#joint.drop
{item:이} 아까보다 훨씬 덜 나와. 어디 막혔나.
{item} 생산이 반도 안 되게 줄었어.
{item:이} 잘 안 나와. 이대로면 곧 모자라겠어.
{item} 생산이 반으로 줄었는데, 네가 줄인 거야?
> 줄였어 = 그럼 됐어.
> 아니 = 그럼 재료나 전기가 끊긴 걸지도 몰라.
{item} 공장 좀 봐야겠어. 평소의 반도 안 나와.
{item:이} 이제 분당 {n}개밖에 안 나와.
#joint.batch
아까 지은 기계 {n}대가 이제 다 돌아가.
기계 {n}대가 한꺼번에 도니까 전기도 꽤 쓰겠다.
새로 지은 기계 {n}대 중에 쉬는 게 하나도 없네.
새 기계 {n}대가 한 번에 다 돌아가네. 잘 지었다.
아까 지은 공장이 전부 돌아가네. 보기 좋다.
#hint.craft
{item:은} 상자에 {n}개 있어. 안 만들어도 돼.
{item} 만드는 중이야? 상자에도 {n}개 있는데.
{item} 급하면 상자에서 꺼내 써. {n}개 있어.
{item:은} 손으로 안 만들어도 돼. 상자에 {n}개 있더라.
상자에 {item} {n}개 있던데, 더 필요해?
> 좀 더 필요해 = 그럼 만들면서 상자 것도 꺼내 써.
> 그걸로 충분해 = 그럼 만들던 건 취소해도 되겠네.
{item} 만들기 전에 상자부터 봐. 꽤 들어 있어.
#hint.duplicate
{item:은} 나도 만들고 있어. 같이 써도 돼.
{item:은} 내 공장에도 좀 쌓여 있어. 갖다 써.
{item} 만들려고? 내 공장에 남는 게 있어.
{item} 모자라면 내가 만든 것도 가져가.
네 {item} 나올 때까지 내 거 써도 돼.
너도 {item} 만드는구나. 나도 만들고 있는데.
#session.tally
이번에 네가 {n}개 지었고, 난 {m}개 지었어.
저장한 김에 세어 보니 네가 지은 게 {n}개야. 벨트까지 쳐서.
이번에 내가 지은 건 {m}개야. 벨트까지 다 합쳐서.
저장했네. 이번에 난 {m}개 지었어.
이번엔 나도 {m}개나 지었어. 네가 지은 건 {n}개고.
네가 벌써 {n}개나 지었네. 내가 본 것만.
이번에 둘이 합쳐서 {what}개 지었어.
이번엔 {item} 더 많이 지었네.
#joint.fuel
네 연료칸이 비었어. 너무 멀리 가지 마.
네 연료칸이 비었어. 가방에 연료 있어?
> 가방에 있어 = 그럼 연료칸으로 옮겨. 그래야 쓸 수 있어.
> 다 썼어 = 그럼 아껴서 가. 남은 에너지가 전부야.
네 에너지가 {n}% 남았어. 넣을 연료 있어?
> 있어 = 다행이다. 지금 넣어 둬.
> 다 비었어 = 그럼 가까운 데만 다녀와.
연료 없이 날고 있네. 남은 에너지는 {n}%야.
네 연료칸에 아무것도 없어. 가방에 있으면 넣어 둬.
네 에너지가 {n}%야. 연료칸은 비었고.
멀리 갈 거면 연료부터 챙겨. 지금 비었어.
#hint.ammo
{item} 탄약이 떨어졌어.
탄약 없는 포탑이 {n}대야.
포탑에 탄약이 없어. 공격받으면 위험해.
{item:은} 탄약이 없어서 한 발도 못 쏴.
{item:이} 비었어. 넣을 탄약 있어?
> 내가 채울게 = 고마워. 부탁할게.
> 없어 = 그럼 좀 만들어 두는 게 좋겠어.
포탑에 탄약이 안 들어가. 벨트가 끊겼을지도 몰라.
{item}에 탄약 좀 미리 넣어 두는 게 좋겠어.
지금 {item:은} 장식이야. 탄약이 없거든.
#joint.base
다크 포그 기지가 {what} 없어졌어.
적 기지 있던 자리에 뭐 지을 거야?
> 발전기 생각 중 = 지열 발전기가 딱이겠네.
> 그냥 두려고 = 그래. 급할 건 없지.
이 행성의 다크 포그 기지가 줄었어.
적 기지가 {n}곳 줄었어. 이제 좀 편하게 짓겠다.
{planet}에서 적 기지가 하나둘 없어지네.
적 기지가 없어졌네. 수고했어.
#say.progress.done
맡긴 일은 다 끝났어.
100%야. 다 했어.
다 끝냈어. 다음 목표를 정해 줘.
다 했어. 다음 목표 볼래?
> 보자 [goal] = 여기서 골라 줘.
> 끝났으면 됐어 = 그래. 그럼 좀 쉴게.
이번 목표는 끝까지 다 했어.
목표는 이미 다 이뤘어. 더 할 건 없어.
어디까지 했냐면, 끝까지 했어.
다 끝냈는데, 다른 일 있어?
> 할 일 있어 [goal] = 여기서 골라 줘.
> 이리 와 [come] = 알았어. 지금 갈게.
> 없어 = 그래. 생기면 말해.
목표 달성했어. 다음은 네가 정해.
#launch.missing
스피어 설계가 바뀌어서 발사를 멈췄어.
내가 짓던 스피어 층이 달라졌어. 한번 봐 줄래?
> 층부터 볼게 [sphere] = 설계 화면 열었어.
> 목표 다시 줄게 [goal] = 여기서 스피어를 다시 골라 줘.
> 그냥 둬 [later] = 그래. 발사는 멈춰 둘게.
스피어 설계가 달라져서 이어 지을 수가 없어.
스피어를 이어서 지으려면 목표를 다시 정해 줘.
> 목표 열어 줘 [goal] = 여기서 스피어를 골라 줘.
> 일단 미루자 [later] = 알았어. 그 얘기는 미뤄 둘게.
스피어에서 빠진 데가 있어. 목표를 다시 주면 채울게.
#launch.overlap
스피어 층을 새로 놓으려는데 네가 그린 층이랑 겹쳐.
스피어 층 사이가 너무 좁아. 한번 봐 줄래?
> 궤도 보자 [sphere] = 설계 화면 열었어. 층 사이를 봐 줘.
> 나중에 [later] = 그래. 그동안 발사는 쉴게.
내 스피어 층을 놓을 자리에 다른 층이 있어.
> 간격 볼게 [sphere] = 그래. 여기 보이는 층이랑 겹쳐.
> 나중에 볼래 [later] = 응. 다음에 얘기하자.
스피어 층이 겹쳐서 발사를 못 하고 있어.
네가 그린 스피어는 안 건드렸어. 대신 내 층을 못 놔.
겹치는 스피어 층을 지워 주면 다시 쏠 수 있어.
#launch.orbit
스피어 층을 더 놓을 자리가 없어. 봐 줄래?
> 창 열어 줘 [sphere] = 설계 화면 열었어.
> 좀 있다가 [later] = 그래. 당분간 안 물을게.
스피어에 층 하나 들어갈 자리가 있어야 시작할 수 있어.
지금 스피어 설계에는 내 층이 들어갈 데가 없어.
스피어에 빈 궤도가 없어서 발사를 못 해.
> 확인할게 [sphere] = 고마워. 안 쓰는 층이 있으면 지워 줘.
> 보류하자 [later] = 그래. 발사는 쉬고 있을게.
별 둘레가 벌써 꽉 찼어. 스피어 층을 더 못 놓겠어.
#save.read
내 작업 기록을 못 읽었어. 동료 창에 자세히 나와.
내 기록을 읽다가 막혔어. 전에 하던 일이 빠졌을 수 있어.
내 작업 기록이 안 읽혀. 다른 저장도 있어?
> 따로 있어 = 그럼 그걸 불러와 봐. 그건 될지도 몰라.
> 이거 하나야 = 공장은 그대로 있어. 내가 다시 살펴볼게.
내 기록이 안 읽혀. 덮어쓰지 말고 새 이름으로 저장해 줘.
저장을 불러왔는데 내 기억이 일부 비었어.
하던 일이 기억 안 나. 내 기록 파일에 문제가 있나 봐.
#save.write
내 작업 기록이 저장 안 됐어. 한 번 더 저장해 줘.
내 기록을 저장하다가 실패했어. 디스크가 꽉 찼는지 봐 줘.
이대로 끄면 내가 하던 일을 잊어버려. 다시 저장해 줘.
저장은 됐는데 내 기록이 빠졌어. 한 번 더 저장해 줘.
내 기록을 저장 못 했어. 공장은 괜찮은데 내 기억이 문제야.
#order.delivered
{item} {n}개 다 줬어. 이제 스피어 마저 할게.
부탁한 건 네 가방에 넣었어. 난 스피어 하러 갈게.
배달 끝났어. 다시 스피어 지을게.
{item} {n}개 줬어. 이제 하던 일 할게.
{item} 잘 써. 난 스피어 이어서 할게.
부탁한 만큼 다 줬어. 스피어는 이어서 할게.
#repair.wait
네가 짓는 데랑 겹칠까 봐 수리는 미뤘어.
네가 먼저 지어. 내 건 나중에 고쳐도 돼.
네가 짓는 중이니까 수리는 좀 이따 할게.
고칠 게 근처에 있는데 네가 짓고 있어서 미뤘어.
> 자리 비워 둬 [keep] = 알았어. 거긴 다시 안 지을게.
> 복구해 줘 [restore] = 알았어. 다시 지을게.
네가 거기서 짓는 중이네. 내 수리는 나중에 할게.
네 공사 끝나면 그때 고칠게. 천천히 해.
#slot.shared
내 물류탑 빈칸 써도 돼. 나도 계속 쓸게.
물류탑에서 네가 설정한 칸은 안 건드릴게.
물류탑 빈칸에 뭐 넣었네. 그대로 둘게.
물류탑 하나를 나눠 쓰면 되겠다. 난 괜찮아.
어차피 비어 있던 칸이야. 물류탑 하나 아꼈네.
#slot.taken
내가 쓰던 물류탑 칸을 바꿨네. 그럼 네가 써.
물류탑 칸 바꾼 거 봤어. 되돌리진 않을게.
물류탑 칸이 바뀌어서 그걸 쓰던 내 공장은 멈출 거야.
물류탑 그 칸이 필요했구나. 난 다른 데를 쓸게.
물류탑에서 내 물건이 빠졌네. 그 칸은 네가 써.
#home.parked
{planet} 공장 일은 잠깐 멈췄어.
{planet}에서 하던 일은 기억해 뒀어. 돌아가면 이어서 할게.
지금은 새 행성이 먼저라 {planet} 일은 미뤘어.
{planet} 공장은 그대로 있어. 새로 짓는 것만 멈췄어.
두 행성에서 한꺼번에 지을 순 없어서 {planet} 공장은 미뤘어.
이번 목표가 다른 데라서 {planet} 공사는 쉬어.
#home.resumed
{planet} 공장 일을 다시 시작할게.
{planet}에서 하던 일을 이어서 할게.
미뤄 뒀던 {planet} 공사를 다시 할 거야.
{planet}에 두고 온 공장으로 돌아왔어.
{planet}에서 어디까지 했는지 기억하고 있어.
{planet} 공장도 다시 볼 때가 됐네.
{planet} 공장은 오랜만이네. 하던 데부터 할게.
#launch.stuck
로켓이 안 나오는 건 {item:이} 모자라서야.
로켓을 더 쏘려면 {item:이} 더 필요해. 그것부터 늘릴게.
발사가 늦는 건 {item} 때문이야. 그것부터 해결할게.
로켓 재료를 따져 봤는데 {item:이} 제일 모자라.
발사가 더디네. {item:을} 더 만들어야겠어.
#coop.release
네 {item} 벨트는 다시 네가 쓰는구나. 난 이제 안 가져갈게.
네 {item} 벨트가 바뀌어서 거기선 이제 안 받을게.
이제 네 벨트에서 {item} 안 가져갈게. 고마웠어.
네 {item} 벨트를 같이 쓰던 건 여기까지야. 고마웠어.
네 벨트에서 얻어 쓰던 {item:은} 이제 따로 구할게.
남는 {item} 잘 썼어. 이제 그 벨트는 너 혼자 써.
#me.come
이리 와 줘.
나 있는 데로 올래?
잠깐 여기로 와 봐.
내 근처에서 좀 기다려 줘.
이쪽으로 와 볼래?
하던 일 멈추고 잠깐 와 줘.
#me.follow
따라와 줘.
나랑 같이 가자.
내 뒤에 따라와.
당분간 같이 다니자.
내가 앞장설게. 따라와.
잠깐 같이 갈래?
#me.work
하던 일 계속해.
이제 각자 할 일 하자.
이제 다시 일해 줘.
하던 거 마저 해 줘.
이제 안 따라와도 돼.
공장 일로 돌아가 줘.
#say.come
그래. 근데 오래는 못 있어.
알았어. 지금 갈게.
지금 갈게. 뭐 필요한 거 있어?
> 응, 가방 보자 [trade] = 그래. 필요한 거 골라.
> 그냥 와 = 그래. 금방 갈게.
여기는 {me}. 지금 그리로 갈게.
네가 있는 데로 갈게. 조금만 기다려.
하던 일 멈추고 갈게.
#say.follow
그래. 조금 떨어져서 따라갈게.
앞장서. 뒤따라갈게.
어디든 가. 따라갈게.
따라갈게. 내 위치도 표시해 둘까?
> 표시해 줘 [mark] = 표시했어. 멀어져도 보일 거야.
> 그냥 갈게 = 그래. 가자.
따라갈게. 대신 이 행성 안에서만이야.
따라갈게. 너무 높이 날면 못 쫓아가.
#say.work
그래. 다시 일할게.
알았어. 하던 일부터 볼게.
알았어. 필요하면 또 불러.
그래. 공장으로 돌아갈게.
응. 하던 거 마저 할게.
#say.cannot.come
지금은 못 가. {what}.
{what}. 지금은 가기 어려워.
미안, 지금은 안 돼. {what}.
지금은 갈 상황이 아니야. {what}.
{what}. 그래서 지금은 못 가.
#escort.end
이제 난 내 일 하러 갈게.
따라다니는 건 여기까지 할게. 필요하면 또 불러.
할 일이 있어서 먼저 갈게.
난 여기까지만 같이 갈게.
한참 같이 다녔네. 이제 일하러 갈게.
#hint.plan
지을 게 많이 남았네. 도와줄까?
> 같이 지어 줘 [build] = 그래. 지을 수 있는 것부터 할게.
자리만 잡아 둔 게 꽤 많네. 같이 지을까?
> 건설 좀 도와줘 [build] = 알았어. 내 드론도 보낼게.
아직 못 지은 게 많네. 내 드론도 보낼까?
> 응, 부탁해 [build] = 알았어. 재료부터 볼게.
혼자 짓기엔 좀 많아 보이는데. 도와줄까?
> 같이 지어 줘 [build] = 그래. 남은 것부터 볼게.
지을 게 많네. 내 건설 드론도 보낼까?
> 응, 거들어 줘 [build] = 알았어. 지금 보낼게.
지을 게 아직 많네. 내 재료도 보탤까?
> 응, 같이 짓자 [build] = 그래. 쓸 만한 게 있나 볼게.
#help.done.build
다 지었어. 내가 {n}개 지었네.
부탁한 거 다 지었어. {n}개야.
같이 짓던 거 끝났어. 내가 한 건 {n}개야.
공사 끝났어. {n}개는 내가 지었어.
이제 더 지을 건 없어. 그중에 내가 지은 건 {n}개야.
네가 잡아 둔 대로 {n}개 지었어.
둘이 하니까 빨리 끝났네. 난 {n}개 지었어.
#help.part.build
여기까지 했어. {n}개가 남았어. {what}.
부탁한 것 중에 {n}개는 못 지었어. {what}.
부탁한 건물 {n}개를 아직 못 지었어. {what}.
지을 수 있는 건 다 지었어. {n}개 남았는데, {what}.
같이 짓던 거 {n}개가 남았어. {what}.
나머지 {n}개는 지금 못 짓겠어. {what}.
#help.return.build
공사하고 남은 재료가 내 가방에 있어. {what}.
> 가방 열어 줘 [trade] = 그래. 필요하면 가져가.
짓고 나니까 {what:이} 남았어. 가져갈래?
> 남은 짐 볼게 [trade] = 그래. 여기서 가져가.
{what:이} 남았어. 안 가져가면 내가 가지고 있을게.
> 가방 보자 [trade] = 그래. 여기 있어.
남은 재료는 {what:이야}. 지금 내 가방에 있어.
> 짐 보여 줘 [trade] = 그래. 여기 있어.
#help.done.fuel
발전기 {n}대에 연료 넣었어.
연료 다 넣었어. 발전기 {n}대야.
부탁한 연료 넣고 왔어. {n}대 채웠어.
꺼져 있던 발전기 {n}대에 연료 채웠어.
연료 넣었어. 발전기 {n}대가 다시 돌 거야.
#help.done.drones
{item}에 드론 {n}대 넣었어.
물류탑에 드론 {n}대 넣었어. 이제 날아다닐 거야.
부탁한 드론 넣었어. {n}대야.
드론 {n}대 넣고 왔어. 가방이 가벼워졌네.
#help.done.link
{item:을} 전력망에 연결했어.
부탁한 데까지 전기 이었어.
이제 {item}에도 전기가 들어가.
{item} 옆에 타워 세웠어. 전기 들어올 거야.
전기 연결 끝났어. 한번 봐 봐.
#help.done.power
발전기 더 지었어.
부탁한 발전기 다 지었어.
{item} 다 지었어. 전기가 좀 늘 거야.
전기 모자라던 데에 발전기 놨어. 이제 좀 나을 거야.
발전소 늘렸어. 전기 걱정은 좀 덜어도 돼.
#help.gone
부탁한 건 이제 안 해도 되겠어. 벌써 해결됐네.
다시 보니까 할 게 없네. 벌써 다 됐더라.
아까 부탁한 건 이미 해결됐더라.
도와주려고 했는데 이미 끝나 있었어.
#help.fail
부탁한 건 못 했어. {what}.
미안, 부탁한 건 끝까지 못 했어. {what}.
{what}. 그래서 부탁한 건 못 했어.
아까 부탁한 일은 안 되겠어. {what}.
{what}. 부탁한 건 이번엔 안 되겠어.
부탁한 일은 하다가 그만뒀어. {what}.
#repair.keep.reduced
{what:은} 빼고 나머지만 돌릴게.
네가 치운 건 다시 안 지을게. 나머지로 돌아가.
{what} 없이도 공장은 돌아가. 그 자리는 비워 둘게.
그 자리는 비워 둘게. 남은 기계로도 돼.
#repair.keep.retired
{what:이} 없으면 그 공장은 못 돌려. 남은 건 10분 뒤에 치울게.
그 공장은 {what:이} 꼭 있어야 해. 10분 뒤에 나머지도 치울게.
알았어. 그 공장은 포기할게. 남은 건 10분 뒤에 치울게.
{what} 없이는 못 쓰는 공장이야. 나머지는 10분 뒤에 치울게.
한 군데가 빠져서 그 공장은 더 못 돌려. 10분 뒤에 치울게.";
        // </lines>

        private static readonly Dictionary<string,List<string>> groups=new Dictionary<string,List<string>>();
        internal sealed class Reply
        {
            internal string Label,Action,Reaction;
        }
        internal static string Name="이카루스";
        private static readonly Dictionary<string,List<Reply>> replies=new Dictionary<string,List<Reply>>();
        internal static List<Reply> Answers(string raw)
        {
            List<Reply> found;
            return raw!=null && replies.TryGetValue(raw,out found) ? found : null;
        }
        private const string Actions=" give later come follow work rest trade goal tech pick sphere keep restore link fuel drones power build mark quiet ";
        private static void ParseReply(string s,string raw,Values test,StringBuilder issues)
        {
            int split=s.IndexOf('=');
            if(raw==null || split<2) { issues.AppendLine("orphan or malformed answer "+s); return; }
            string label=s.Substring(1,split-1).Trim(),reaction=s.Substring(split+1).Trim(),action="";
            int start=label.IndexOf('[');
            if(start>=0 && label.EndsWith("]",StringComparison.Ordinal))
            {
                action=label.Substring(start+1,label.Length-start-2).Trim();
                label=label.Substring(0,start).Trim();
                if(action.Length==0 || action.IndexOf(' ')>=0 || !Actions.Contains(" "+action+" "))
                { issues.AppendLine("unknown action "+s); return; }
            }
            var list=Answers(raw);
            string caption=Format(label,test);
            if(label.Length==0 || label.Length>10 || label.Contains("[") || label.Contains("]") ||
                caption==null || reaction.Length==0 || Format(reaction,test)==null || list!=null && list.Count>=3)
            { issues.AppendLine("invalid answer "+s); return; }
            if(list==null) replies[raw]=list=new List<Reply>(3);
            list.Add(new Reply { Label=label,Action=action,Reaction=reaction });
        }
        private static readonly string errors;
        static CompanionLines()
        {
            var issues=new StringBuilder();
            var seen=new HashSet<string>();
            string key=null,previous=null;
            var test=new Values { Item="값",N=1,Planet="별",Tech="기술",Star="별",What="일",M=1,Me="동이" };
            foreach(string raw in Pool.Split(new char[]{'\n'}))
            {
                string s=raw.Trim();
                if(s.Length==0 || s.StartsWith("//",StringComparison.Ordinal)) continue;
                if(s[0]=='#')
                {
                    previous=null; key=s.Substring(1).Trim();
                    if(key.Length==0) issues.AppendLine("empty cue name");
                    if(!groups.ContainsKey(key)) groups[key]=new List<string>();
                    else issues.AppendLine("duplicate cue "+key);
                    continue;
                }
                if(s[0]=='>') { ParseReply(s,previous,test,issues); continue; }
                if(key==null) { issues.AppendLine("missing cue "+s); continue; }
                if(!seen.Add(s)) issues.AppendLine("duplicate line "+key+" "+s);
                previous=s;
                if(Format(s,test)==null) issues.AppendLine("unknown placeholder or broken particle "+key+" "+s);
                groups[key].Add(s);
            }
            foreach(var p in groups) if(p.Value.Count==0) issues.AppendLine("empty cue "+p.Key);
            errors=issues.ToString();
        }
        internal static string Check() { return errors; }
        internal static List<string> Find(ref string key)
        {
            List<string> lines;
            while(!string.IsNullOrEmpty(key))
            {
                if(groups.TryGetValue(key,out lines) && lines.Count!=0) return lines;
                int cut=key.LastIndexOf('.');
                if(cut<0) break;
                key=key.Substring(0,cut);
            }
            return null;
        }
        internal struct Values
        {
            internal string Item,Planet,Tech,Star,What,Me;
            internal int? N,M;
        }
        private static string Particle(string word,string p)
        {
            int i=word.Length-1;
            while(i>=0 && (char.IsWhiteSpace(word[i]) || ")]}>」』】〉》〕）］｝｣”’\"'〗〙〛＞".IndexOf(word[i])>=0)) i--;
            if(i<0) return null;
            char c=char.ToUpperInvariant(word[i]);
            int last=c>='가' && c<='힣' ? (c-'가')%28 : "178LR".IndexOf(c)>=0 ? 8 :
                "036MN".IndexOf(c)>=0 ? 1 : 0;
            switch(p)
            {
                case "을": return last==0 ? "를" : p;
                case "이": return last==0 ? "가" : p;
                case "은": return last==0 ? "는" : p;
                case "과": return last==0 ? "와" : p;
                case "으로": return last==0 || last==8 ? "로" : p;
                case "아": return last==0 ? "야" : p;
                default:
                    if(string.IsNullOrEmpty(p) || p[0]!='이') return null;
                    return last==0 ? p.Substring(1) : p;
            }
        }
        internal static string Format(string s,Values v)
        {
            if(s.IndexOf('{')<0) return s.IndexOf('}')<0 ? s : null;
            var output=new StringBuilder();
            for(int i=0;i<s.Length;i++)
            {
                if(s[i]=='}') return null;
                if(s[i]!='{') { output.Append(s[i]); continue; }
                int end=s.IndexOf('}',i+1);
                if(end<0) return null;
                var a=s.Substring(i+1,end-i-1).Split(new char[]{':'});
                string value;
                switch(a[0])
                {
                    case "n": value=v.N.HasValue ? v.N.Value.ToString("N0",CultureInfo.InvariantCulture) : null; break;
                    case "m": value=v.M.ToString(); break;
                    case "me": value=v.Me ?? Name; if(value=="동료") return null; break;
                    case "planet": value=v.Planet; break;
                    case "tech": value=v.Tech; break;
                    case "star": value=v.Star; break;
                    case "what": value=v.What; break;
                    case "item": value=v.Item; break;
                    default: return null;
                }
                if(string.IsNullOrEmpty(value) || a.Length>2) return null;
                output.Append(value);
                if(a.Length==2)
                {
                    string particle=Particle(value,a[1]);
                    if(particle==null) return null;
                    output.Append(particle);
                }
                i=end;
            }
            return output.ToString();
        }
        // Only known phrases and short Korean names may reach the HUD.
        private static readonly string[,] actions={
            { "작업대 놓을 자리", "작업대 놓을 곳을 찾고 있어" },
            { "작업대로 이동", "작업대로 가고 있어" },
            { "다른 행성에서 공격", "다른 행성에서 공격이 잦아들길 기다려" },
            { "미결제 전력", "전에 짓던 공장에 전기를 댈 방법을 찾아" },
            { "이미 지불한 건설", "드론이 전에 맡긴 건물을 지으러 가길 기다려" },
            { "완공 · 전용 창고", "상자에 남은 솔라세일을 챙기고 있어" },
            { "공유 투입구", "재료를 같이 받을 곳을 확인했어" },
            { "중간재 보충", "연구에 쓸 부품을 가져올 길을 찾아" },
            { "수거 경로와 우회로", "물건을 가지러 갈 길을 찾아" },
            { "다른 조달 경로", "다른 곳에서 재료를 구해 볼게" },
            { "이번 착공", "공사에 쓸 수 있게 쉬고 있는 기계를 가져와" },
            { "수출 기지 첫 입고", "보낼 짐이 물류탑에 잘 들어오는지 봐" },
            { "축전지 랙", "축전지를 충전할 곳을 확인하고 있어" },
            { "항성계 광맥", "근처 행성에서 광맥을 찾고 있어" },
            { "원격 광맥", "다른 행성의 광맥을 보고 있어" },
            { "원격 채굴 선행", "다른 행성에서 캐려면 필요한 연구가 있어" },
            { "수출 기지 자재", "다른 행성에 세울 물류탑 부품을 챙기고 있어" },
            { "광선 수신기", "광선 수신기에서 광자가 나오는지 봐" },
            { "발사체 도착", "로켓이 스피어에 닿길 기다려" },
            { "연구소별로 확보한", "연구소마다 남은 큐브로 연구하고 있어" },
            { "해시", "연구가 얼마나 남았는지 보고 있어" },
            { "연구 일시 정지", "연구가 쉬는 동안 다른 재료를 챙길게" },
            { "출장 준비를 잠시", "출장 준비를 잠시 미뤘어" },
            { "물류 기지 작업을 잠시", "물류탑은 조금 있다가 다시 볼게" },
            { "기존 연구 유지", "먼저 고른 연구가 끝나길 기다려" },
            { "기존 연구 대기열", "먼저 고른 연구가 끝나길 기다려" },
            { "기존 연구소", "연구소에 모자란 큐브를 채우고 있어" },
            { "연구 선행 조건", "다음에 뭘 연구할지 보고 있어" },
            { "선행 연구 해금", "먼저 필요한 연구가 끝나길 기다려" },
            { "개척 설비", "다른 행성에 지은 건 두고 다른 길을 찾아" },
            { "개척 재개", "여기서 재료를 더 모아서 다시 떠날게" },
            { "발전 단지용 석탄", "발전소까지 석탄을 나를 길을 만들고 있어" },
            { "착공 자재", "공사에 쓸 부품을 만들고 있어" },
            { "발전 단지", "발전소를 늘리고 있어" },
            { "전력이 모자라 가동", "전기가 다시 들어오길 기다리고 있어" },
            { "발전·송전", "전기가 모자라서 발전소 놓을 곳을 봐" },
            { "전력망과 공장", "공장에 전기가 충분한지 보고 있어" },
            { "가방 정리", "가방에 자리를 만들고 있어" },
            { "동료 창고까지", "내 상자까지 갈 길을 찾고 있어" },
            { "수입 기지 부지", "짐을 받을 물류탑 자리를 찾아" },
            { "공동 생산용 물류 기지", "같이 쓸 물류탑 자리를 찾아" },
            { "물류 기지의 화물", "물류탑에 짐을 받으러 가" },
            { "수입 기지", "다른 행성에서 직접 가져올게" },
            { "기지 에너지", "화물선이 짐을 가져오길 기다려" },
            { "수송선 첫 화물", "화물선이 실어 온 첫 짐이 상자에 들어오는지 보고 있어" },
            { "원격 지형", "다른 행성에 지을 자리를 살펴보고 있어" },
            { "원정에 필요한", "다른 행성에 갈 연료를 챙기고 있어" },
            { "원정 장비", "광산에 가져갈 장비가 나오길 기다려" },
            { "원정 광산", "다른 행성에 지을 광산 재료를 챙기고 있어" },
            { "연구소로 매트릭스", "연구소에 큐브를 가져가는 중이야" },
            { "연구소에 매트릭스", "연구소에 큐브를 넣고 있어" },
            { "연구소에서 납품된", "연구소에서 가져다준 큐브를 쓰고 있어" },
            { "연구소 벨트", "벨트로 연구소에 큐브를 보내고 있어" },
            { "연구 전용 창고", "상자에서 연구소로 큐브를 보내고 있어" },
            { "마지막 연구분", "남은 큐브로 연구를 마무리하고 있어" },
            { "연구 자재", "연구에 쓸 재료를 구할 길을 찾아" },
            { "연구소 공급", "연구소에 재료를 보낼 길을 찾아" },
            { "연구소 보급", "연구소까지 갈 길을 찾아" },
            { "공급 창고", "재료를 넣을 상자를 확인하고 있어" },
            { "공급망 재계산", "재료를 어디서 가져올지 다시 보고 있어" },
            { "생산망 재계산", "공장에서 얼마나 만들 수 있을지 다시 보고 있어" },
            { "완성된 상류", "지어 둔 공장에 맞춰 조립기를 얼마나 놓을지 보고 있어" },
            { "미완성 설비", "짓다 만 건물을 살펴보고 있어" },
            { "이미 결제한", "지을 자리가 막혀서 잠깐 기다려" },
            { "기설 발사대", "발사대에 재료가 잘 오는지 보고 있어" },
            { "기존 발사대", "발사대에 벨트가 잘 이어졌는지 봐" },
            { "발사가 정체", "발사가 왜 멈췄는지 보고 있어" },
            { "태양 돛 궤도 대기", "솔라세일을 쏠 궤도가 열리길 기다려" },
            { "발사 보류", "설계가 바뀌어서 발사를 잠깐 멈췄어" },
            { "우회로를 다시", "길이 막혀서 돌아갈 길을 찾아" },
            { "새 목표를", "맡은 일을 준비하고 있어" },
            { "광맥까지", "광맥까지 갈 길을 찾고 있어" },
            { "채굴할 위치까지", "광맥 쪽으로 돌아가고 있어" },
            { "채굴 설비 해금", "채굴기 연구를 기다리고 있어" },
            { "연료칸 보충", "석탄으로 연료를 채우고 있어" },
            { "연료 일괄 장전", "석탄을 연료칸에 넣고 있어" },
            { "보관함으로 연료", "수소 연료봉을 가지러 가" },
            { "작업지로 비행", "공사 현장으로 날아가고 있어" },
            { "작업지 착륙", "공사할 곳에 내리고 있어" },
            { "분류기에서 보관함", "상자에 물건이 들어오는지 보고 있어" },
            { "보관함 입고 확인", "상자에 잘 들어오는지 보고 있어" },
            { "건설 위치로 이동", "{b} 지을 곳으로 가고 있어" },
            { "다음 벨트", "벨트를 따라 다음 구간으로 가" },
            { "건설 중", "{b} 짓고 있어" },
            { "작업 행성의 건물", "지을 자리랑 주변 건물을 확인해" },
            { "Logistics bench", "운송에 쓸 부품을 준비하고 있어" },
            { "출력 벨트", "첫 제품이 나오는지 보고 있어" },
            { "추가 수송", "연구에 쓸 티타늄 광석을 더 옮겨" },
            { "본거지 부지 부족", "자리가 좁아서 다른 행성에 공장을 늘려" },
            { "건설 자재 확인", "{b} 지을 재료를 확인하고 있어" },
            { "상류 생산 라인", "원료를 어디서 받을지 다시 보고 있어" },
            { "흑연 공급", "화력 발전소에 흑연을 연결하고 있어" },
            { "건설 부지", "건물 자리랑 벨트 놓을 길을 찾아" },
            { "선행 설비 연구", "먼저 필요한 설비부터 연구할게" },
            { "전력망 증설", "공장에 전기를 더 끌어오고 있어" },
            { "건설 완료", "{b} 다 지었어" },
            { "검증 완료", "채굴기랑 전력 연결까지 확인했어" },
            { "Hub export", "다른 행성에 보낼 짐을 준비해" },
            { "연구소에서 매트릭스", "연구소에서 큐브를 쓰고 있어" },
            { "다음 단계 공장", "연구 재료가 모여서 다음 공장을 지어" },
            { "생산 연구소에 다이아몬드", "연구소에 다이아몬드를 채워 줬어" },
            { "수소 항성계", "수소를 실어 올 준비 중이야" },
            { "다이슨 스피어 전면", "스피어 다 지었어" },
            { "최종 출력에서", "마지막 벨트까지 물건이 나왔어" },
            { "첫 석탄", "화력 발전기에 석탄을 넣고 있어" },
            { "Dyson SP", "스피어에 뼈대랑 외피를 붙이고 있어" },
            { "보관함 옆 부지", "철 상자 옆에 기어 공장 자리를 봐" },
            { "장거리 원료 벨트", "원료 벨트를 나눠서 잇고 있어" }
        };
        private static readonly string[,] namedActions={
            { "^작업대에서 (.+?) 만드는 중", "작업대에서 {item:을} 만들고 있어" },
            { "^작업대에서 (.+?) 만들 준비", "작업대에서 {item:을} 만들 준비 중이야" },
            { "^(.+?) 연구 재료 대기", "연구에 쓸 {item:이} 모자라" },
            { "^(.+?) 재고가 이미 충분", "{item:이} 충분해서 안 가도 돼" },
            { "^가방 정리 · (.+?) (?:전용 보관함|동료 창고|[0-9]+개)", "{item:을} 상자에 넣고 있어" },
            { "^(.+?) 원료 전용 채굴기", "{item:을} 캘 채굴기를 놓고 있어" },
            { "^(.+?) (?:개척 공장 준비|원격 공장 부지)", "다른 행성에서 {item} 만들 자리를 찾아" },
            { "^(.+?) 개척 공장 수거", "다른 행성에서 {item:을} 챙기고 있어" },
            { "^(.+?) (?:원정 준비|무인 채굴 원정|항성계 물류)", "다른 행성에서 {item:을} 가져올 준비 중이야" },
            { "^(.+?) (?:상시 원료 수입|상시 수입 벨트)", "물류탑에 {item} 받을 벨트를 이어" },
            { "^(.+?) 수입 기지의 연구용", "물류탑에서 연구에 쓸 {item:을} 가져와" },
            { "^(.+?) 조달 후 원격", "{item:을} 더 챙겨서 다시 떠날게" },
            { "^(.+?) (?:상시 생산망 착공|소규모 자동 생산|자동 생산 라인)", "{item} 만들 공장을 준비하고 있어" },
            { "^(.+?) (?:상시 공급|공급 증설|생산량 재계산|공급 부족)", "{item:을} 더 구할 방법을 찾아" },
            { "^(.+?) (?:첫 입고|주문분 입고|입고 재확인)", "{item:이} 잘 들어오는지 보고 있어" },
            { "^(.+?) (?:보유 자재로 스시벨트|투입 경로)", "{item} 만들 재료를 벨트에 실을 준비 중이야" },
            { "^(.+?) 착공 예정지", "{item} 만들 자리를 다시 찾아" },
            { "^(.+?) 출고 정체", "{item:을} 상자로 옮기고 있어" },
            { "^(.+?) 연구 변경", "{item} 대신 뭘 연구할지 보고 있어" },
            { "^(.+?) (?:첫 생산분 조달|연구 중간재|확보 후 개척)", "{item:을} 먼저 챙기고 있어" },
            { "^(.+?) (?:입고된 광석|제련용)", "{item:을} 만들 광석을 준비하고 있어" },
            { "^(.+?) 스시벨트용", "{item} 만들 재료를 한 벨트로 보내고 있어" },
            { "^(.+?) 투입 필터", "{item:을} 옮길 분류기를 다시 놓고 있어" },
            { "^(.+?) (?:재고 수거|수거 위치|보관함으로 이동)", "{item:을} 가지러 가는 중이야" },
            { "^(.+?) (?:증설 완료|전달 완료)", "{item:이} 잘 나오는지 보고 있어" },
            { "^(.+?) (?:직접 운송 완료|직접 수거)", "{item:을} 직접 가져왔어" },
            { "^(.+?) 적도 궤도 채집기", "{item:을} 모을 채집기를 적도에 놓고 있어" },
            { "^기체 제작 중 (.+?) ×", "{item:을} 직접 만들고 있어" },
            { "^채굴 중 (.+)$", "{item:을} 캐고 있어" },
            { "^연구 중 (.+)$", "{item} 연구 중이야" },
            { "^(.+) 설치 지점", "{item} 놓을 곳으로 가" },
            { "^(.+?) (?:채굴기 잉여분|생산 설비의 잉여)", "남는 {item:을} 가지러 가" },
            { "^(?:채굴기에서 |생산 설비에서 |제작과 병행해 |생산 벨트에서 )(.+?)(?: 잉여분| 일괄)? [0-9]+개? .*수거", "{item:을} 챙기고 있어" },
            { "^(?:생산 설비에서 |제작과 병행해 |생산 벨트에서 )(.+?) (?:일괄 수거|잉여분)", "{item:을} 가져오고 있어" },
            { "^제작과 병행해 (.+?) 수거하러", "{item} 가지러 가는 중이야" },
            { "^(.+?) 보관함으로 연료", "{item:을} 가지러 가" },
            { "^(.+?) (?:물류탑 재고 |건설용 보관함에서 [0-9]+개 )?수거", "{item:을} 가져오고 있어" },
            { "^(.+ 광석) 생산 부지", "{item} 캘 자리를 찾아" },
            { "^(.+?) 생산 부지", "{item} 만들 자리를 찾아" },
            { "^(.+?) 건설 재검토", "{item} 공장 자리를 다시 보고 있어" },
            { "^(.+?) 전용 보관함과", "{item} 상자에 분류기를 달고 있어" },
            { "^(.+?) 전용 보관함", "{item} 상자를 연결할 길을 찾아" },
            { "^(.+?) · 연결할 생산", "{item} 만드는 순서를 맞추고 있어" },
            { "^(.+?) 중간재 공급 확인", "{item} 재료가 잘 오는지 보고 있어" },
            { "^(.+?) 연구 완료", "{item} 끝났어. 다음 연구를 보고 있어" },
            { "^(.+?) 공장 가동", "상자에 첫 {item:이} 들어왔어" },
            { "^(.+?) 우선 연구", "{item} 먼저 연구할게" },
            { "^(.+?) (?:채굴 부지|원격 광산)", "{item} 캘 곳을 보고 있어" },
            { "^(.+?) 수출 기지", "{item} 보낼 곳에 벨트 길을 찾아" },
            { "^(.+?) 원격 수송", "{item:을} 실어 나르는 중이야" },
            { "^(.+?) 채굴기 입고", "{item} 채굴량을 확인하고 있어" },
            { "^(.+?) 채굴기와 발전기", "{item} 광산에 전기를 대고 있어" },
            { "^(.+?) ×[0-9]+ 확보", "{item:을} 모으고 있어" },
            { "^(.+?) 자동 생산망", "{item} 공장을 늘리고 있어" },
            { "^(.+?) [0-9.]+개/분으로 남은", "{item} 생산량을 다시 맞추고 있어" },
            { "^설치 (.+?) ×", "{item} 설치를 준비하고 있어" },
            { "^(.+?) [0-9]+/[0-9]+$", "벨트에 {item:을} 넣고 있어" }
        };
        private static string BlockName(string s)
        {
            int i=s.IndexOf("Blocks ",StringComparison.Ordinal);
            if(i<0) return "설비";
            string key=s.Substring(i+7).Split(new char[]{' ','\n','/'})[0].TrimEnd("0123456789".ToCharArray());
            switch(key)
            {
                case "Import": return "수입 광석 제련소";
                case "ImportShips": case "MineFleet": case "Ships": return "화물선";
                case "GasFleet": return "궤도 수집기";
                case "Pad": case "PadBox": case "GraphitePad": case "Depot": case "ColliderBank": case "ImportReserve": return "공급 정거장";
                case "Landing": case "LandingSlot": case "MineInlet": case "GasInlet": return "수입 정거장";
                case "Ore": case "Well": return "광산";
                case "Reform": case "Refine": case "RefineMore": return "정유 시설";
                case "RefineryKits": return "정유 설비 공장";
                case "Crack": return "정제유 분해 시설";
                case "Smelt": return "제련소";
                case "ImportFe": return "철 제련소";
                case "Copper": case "ImportCu": return "구리 제련소";
                case "Magnet": return "자석 제련소";
                case "Bricks": return "석재 제련소";
                case "Crystal": return "규소 결정 공장";
                case "Alloy": return "티타늄 합금 공장";
                case "Kits": return "건설 부품 공장";
                case "Drones": return "드론 공장";
                case "Boosters": case "Thrusters": return "추진체 공장";
                case "Fusion": return "핵융합 발전소";
                case "Heat": return "화력 발전소";
                case "LaunchDeuterium": return "중수소 설비";
                case "Component": return "스피어 부품 공장";
                case "Rocket": return "로켓 공장";
                case "Silos": return "수직 발사대";
                case "Frame": case "LaunchFrame": return "프레임 재료 공장";
                case "Nanotube": case "LaunchTubes": return "나노튜브 공장";
                case "Graphene": return "그래핀 공장";
                case "Container": return "입자 용기 공장";
                case "Ring": return "초자기장 고리 공장";
                case "QChip": return "양자 칩 공장";
                case "Casimir": return "카시미르 결정 공장";
                case "TiCrystal": return "티타늄 결정 공장";
                case "Glass": return "유리 공장";
                case "Prism": case "Prisms": return "프리즘 공장";
                case "PadLens": return "중력 렌즈 공장";
                case "Exciters": return "익사이터 공장";
                case "Circuit": return "회로 기판 공장";
                case "Turbine": return "터빈 공장";
                case "Gear": return "기어 공장";
                case "Tap": return "공급 벨트";
                case "Crew": case "Drone": return "화물 드론";
                case "Coat": case "SprayBase": return "분무기";
                case "Lifeline": return "티타늄 직접 운송";
                case "Carbon": return "흑연 공장";
                case "Acid": return "황산 공장";
                case "Blue": return "파란 큐브 공장";
                case "Red": return "빨간 큐브 공장";
                case "Yellow": return "노란 큐브 공장";
                case "Purple": return "보라 큐브 공장";
                case "Green": return "초록 큐브 공장";
                case "Cube": return "큐브 공장";
                case "Plastic": return "플라스틱 공장";
                case "Organic": return "유기 결정 공장";
                case "Steel": return "강철 공장";
                case "Iron": return "철 제련소";
                case "Diamond": return "다이아몬드 공장";
                case "Study": return "연구소";
                case "Recycle": return "재활용 설비";
                case "ProcessorReserve": case "Chips": return "프로세서 공장";
                case "Spray": return "분무기";
                case "WindKits": return "풍력 발전기 공장";
                case "Wind": return "풍력 발전기";
                case "SiloStock": return "수직 발사대";
                case "Deuterium": return "중수소 설비";
                case "Ejectors": case "GunStock": return "이젝터";
                case "Coil": return "자기 코일 공장";
                case "TiGlass": return "티타늄 유리 공장";
                case "Strange": return "기묘체 공장";
                case "Rod": return "연료봉 공장";
                case "Sail": return "솔라세일 공장";
                case "Broadband": return "광대역 공장";
                default: return "물류 설비";
            }
        }
        // Work on a row of the station network reads "Blocks <name> <step> <text of
        // the builder>". Leaves the builder's text in the line, without the title.
        private static readonly string[] pairedNames={"Cube valve","Crack valve","Reform valve","Launch inlet","Wide inlet",
            "Heat reserve","Drone stock","Spray survey"};
        private static readonly string[] rowSteps={"lifeline kit","processors visit","gas inlet","processors","turbines","manifest",
            "collect","recover","export","survey","flight","repair","inlet","setup","clear","fleet","limit","orbit","place","coat",
            "wind","plan","kit"};
        internal static bool RowWork(ref string line,out string step)
        {
            step=null;
            if(line!="Blocks" && !line.StartsWith("Blocks ",StringComparison.Ordinal)) return false;
            string rest=line.Substring(6).Trim(), name=null, phase="";
            line="";
            if(rest.Length==0) { step="다음 작업 확인 중"; return true; }
            foreach(string pair in pairedNames)
                if(rest==pair || rest.StartsWith(pair+" ",StringComparison.Ordinal)) name=pair;
            if(name==null) name=rest.Split(new char[]{' '})[0];
            string tail=rest.Substring(name.Length).Trim();
            foreach(string p in rowSteps)
                if(tail==p || tail.StartsWith(p+" ",StringComparison.Ordinal))
                { phase=p; tail=tail.Substring(p.Length).Trim(); break; }
            if(tail==name || tail.StartsWith(name+" ",StringComparison.Ordinal)) tail=tail.Substring(name.Length).Trim(' ','·');
            if(tail=="행성 물류 공급 벨트" || !System.Text.RegularExpressions.Regex.IsMatch(tail,"[가-힣]")) tail="";
            line=tail;
            string block=BlockName("Blocks "+name);
            switch(phase)
            {
                case "place": step=block+" 건설 중"; break;
                case "kit": case "lifeline kit": case "manifest": case "fleet": case "orbit": step=block+" 자재 준비 중"; break;
                case "survey": case "plan": step=block+" 부지 확인 중"; break;
                case "clear": step="건설 부지 정리 중"; break;
                case "flight": step="광산 자재 운송 중"; break;
                case "recover": step=block+" 정리 중"; break;
                case "repair": step="빠진 설비 복구 중"; break;
                case "wind": case "turbines": step=block+" 전력 연결 중"; break;
                case "limit": step="정거장 설정 조정 중"; break;
                case "inlet": case "gas inlet": step="수입 정거장 설정 중"; break;
                case "collect": step="발사 자재 수거 중"; break;
                case "export": step="공급 벨트 연결 중"; break;
                case "setup": step=block+" 가동 준비 중"; break;
                case "processors": case "processors visit": step="프로세서 운반 중"; break;
                case "coat": step="분무기 설치 중"; break;
                default: step=block+" 준비 중"; break;
            }
            return true;
        }
        private static readonly System.Text.RegularExpressions.Regex[] patterns=Patterns();
        private static System.Text.RegularExpressions.Regex[] Patterns()
        {
            var result=new System.Text.RegularExpressions.Regex[namedActions.GetLength(0)];
            for(int i=0;i<result.Length;i++) result[i]=new System.Text.RegularExpressions.Regex(namedActions[i,0]);
            return result;
        }
        internal static string Plain(string status)
        {
            if(string.IsNullOrEmpty(status)) return null;
            int end=status.IndexOf(" event=",StringComparison.Ordinal);
            string s=(end<0 ? status : status.Substring(0,end)).Trim();
            if(s.StartsWith("작업대 설치 · ",StringComparison.Ordinal) || s.Contains("\n작업대 설치 · "))
                return "작업대를 놓고 있어";
            int split=Math.Max(s.LastIndexOf('\n'),s.LastIndexOf(" / ",StringComparison.Ordinal));
            if(split>0 && split+3<s.Length && s[split]!='\n' && char.IsDigit(s[split+3]))
                split=Math.Max(s.LastIndexOf('\n'),s.LastIndexOf(" / ",split-1,StringComparison.Ordinal));
            if(split>=0) s=s.Substring(split+(s[split]=='\n' ? 1 : 3)).Trim();
            if(s.StartsWith("기체 제작과 병행해 ")) s=s.Substring("기체 제작과 병행해 ".Length);
            if(CompanionActivity.RowReason(s)) return s;
            if(s=="Blocks") return "다음에 뭘 지을지 보고 있어";
            if(s.StartsWith("Blocks",StringComparison.Ordinal))
            {
                string b=BlockName(s);
                if(s.Contains("우회로")) return "막힌 곳을 돌아갈 길을 찾아";
                if(s.Contains(" survey")) return b+" 자리를 보고 있어";
                if(s.Contains(" kit")) return b+" 만들 재료를 모으고 있어";
                if(s.Contains(" flight")) return "광산에 쓸 짐을 싣고 날아가";
                if(s.Contains(" recover")) return b+" 정리 중이야";
                if(s.Contains(" limit")) return "물류가 막힌 곳을 확인하고 있어";
                if(s.Contains(" wind")) return b+"에 전기를 대고 있어";
                if(s.Contains(" collect")) return "발사대에 쓸 자재를 챙기고 있어";
                if(s.Contains(" place")) return b+" 짓고 있어";
                return b+" 준비 중이야";
            }
            int dot=s.IndexOf(" · ",StringComparison.Ordinal);
            if(dot>=0 && (s.Contains("호 행성") || s.Contains("号星") || s.StartsWith("지원 ·") ||
                s.Contains("보충 ·") || s.Contains("반영 ·") || s.Contains("정량 투입 ·") || s.Contains(" · 설치 ")))
                s=s.Substring(dot+3);
            if(s.Contains("생산망 ") && s.Contains(" 생산 부지"))
            {
                int at=s.IndexOf(" 생산 부지",StringComparison.Ordinal);
                s=s.Substring(s.LastIndexOf('·',at)+1).Trim();
            }
            for(int i=0;i<namedActions.GetLength(0);i++)
            {
                var m=patterns[i].Match(s);
                if(!m.Success) continue;
                string name=m.Groups[1].Value.Trim();
                int half=name.Length/2;
                if(half>0 && name[half]==' ' && name.Length%2==1 && name.Substring(0,half)==name.Substring(half+1)) name=name.Substring(0,half);
                if(name.Length>0 && name.Length<=24 && System.Text.RegularExpressions.Regex.IsMatch(name,"^[가-힣 ]+(?: ?Mk[.]? ?(?:I{1,3}|[1-3ⅠⅡⅢ]))?$"))
                    return Format(namedActions[i,1],new Values { Item=name });
            }
            for(int i=0;i<actions.GetLength(0);i++)
                if(s.Contains(actions[i,0])) return actions[i,1].Replace("{b}",BlockName(status));
            return null;
        }
        internal static string Now(string kind,string item)
        {
            string key="now."+kind;
            var lines=Find(ref key);
            var values=new Values { Item=item,What=item };
            if(lines!=null) foreach(string line in lines)
            {
                string text=Format(line,values);
                if(!string.IsNullOrEmpty(text)) return text;
            }
            return "다음 일을 보고 있어";
        }
    }

    internal sealed class CompanionVoice
    {
        internal enum Amount { Off, Little, Normal, Much }
        internal sealed class Said { internal string Text; internal bool Human; internal long Tick; internal float At; }
        internal readonly List<Said> Log=new List<Said>(60);
        internal Amount Setting=Amount.Normal;
        private static long resume;
        internal static bool Paused { get { return DateTime.UtcNow.Ticks<System.Threading.Interlocked.Read(ref resume); } }
        internal static void Fail(Exception ex)
        {
            if(Paused) return;
            System.Threading.Interlocked.Exchange(ref resume,DateTime.UtcNow.AddSeconds(60).Ticks);
            try { Debug.LogWarning(ex); } catch(Exception) { }
        }
        internal sealed class Question
        {
            internal string Cue,Text,Subject;
            internal int Item,Grid;
            internal long Asked;
            internal PlanetFactory Factory;
            internal int[] Targets;
            internal Func<int,bool> ValidTarget;
            internal float At;
            internal readonly List<CompanionLines.Reply> Options=new List<CompanionLines.Reply>(3);
            internal readonly List<CompanionLines.Reply> Buttons=new List<CompanionLines.Reply>(3);
        }
        internal Func<string,Question,bool> CanDo;
        internal Func<string,bool> Pending;
        private bool quoting;
        internal Question Open;
        private Request choosing;
        private string reaction;
        private float reactAt;
        internal bool Showing { get { return Open!=null && Open.At==last && Open.Text==speech; } }
        internal bool RefreshButtons(float time)
        {
            if(Open==null) return false;
            if(time>=Open.At+180) { Open=null; return false; }
            Open.Buttons.Clear();
            foreach(var option in Open.Options)
                if(CanDo==null ? option.Action=="" : CanDo(option.Action,Open)) Open.Buttons.Add(option);
            return Open.Buttons.Count>0;
        }
        internal void Answered(CompanionLines.Reply reply,float time)
        {
            now=time;
            if(reply.Action=="later") cooldown[Open.Subject]=now+1800;
            Record(reply.Label,true);
            if(Showing) { until=now; speech=null; }
            Open=null;
            reaction=reply.Reaction; reactAt=time+.6f;
        }
        internal void Respond(float time)
        {
            if(reaction==null || time<reactAt) return;
            now=time; answering=true;
            Record(reaction,false);
            reaction=null;
        }
        private bool Eligible(string raw,CompanionLines.Values values)
        {
            var answers=CompanionLines.Answers(raw);
            if(choosing==null) return answers==null;
            float ready;
            var r=choosing;
            if(answers==null && r.Topic!=null) return true;
            if(answers!=null && reaction!=null) return false;
            string subject="later/"+(r.Item>0 && (Starts(r.Cue,"ask.") || r.Cue.Contains("need") ||
                r.Cue=="say.help.item" || r.Cue=="give.far" || r.Cue=="give.none" || r.Cue=="idle.wait" || r.Cue=="work.wait" || r.Cue=="ore.short" ||
                r.Cue=="say.help.cube" || r.Cue=="tech.wait") ? r.Item.ToString() :
                r.Cue.Contains("power") ? "power" : r.Cue=="tech" || r.Cue=="tech.empty" || r.Cue=="say.help.queue" ||
                r.Cue=="order.done.research" || Starts(r.Cue,"tech.") && answers!=null && answers.Exists(x=>x.Action=="pick") ?
                "research" : Starts(r.Cue,"launch.") && r.Cue!="launch.stuck" ? "launch" : r.Cue);
            if(cooldown.TryGetValue(raw,out ready) && ready>now ||
                cooldown.TryGetValue(subject,out ready) && ready>now) return false;
            if(answers==null) return true;
            var q=new Question { Cue=r.Cue,Subject=subject,Item=r.Item,At=now,Text=CompanionLines.Format(raw,values),
                Targets=r.Targets,ValidTarget=r.ValidTarget,Asked=GameMain.gameTick,
                Factory=w==null ? null : w.Site,Grid=w==null ? 0 : r.Cue=="power.spare" ? values.N ?? w.GridId : w.GridId };
            // A line may offer to do something only while one of the things it
            // offers can be done.
            bool offer=false,possible=false;
            foreach(var reply in answers)
            {
                string label=CompanionLines.Format(reply.Label,values),text=CompanionLines.Format(reply.Reaction,values);
                if(label==null || label.Length>10 || text==null) continue;
                var choice=new CompanionLines.Reply { Label=label,Reaction=text,Action=reply.Action };
                q.Options.Add(choice);
                bool usable=CanDo==null ? choice.Action=="" : CanDo(choice.Action,q);
                if(usable) q.Buttons.Add(choice);
                if(choice.Action=="" || choice.Action=="later") continue;
                offer=true; possible|=usable;
                if(!usable && Pending!=null && (r.Hold==0 || now<r.Hold) && Pending(choice.Action)) quoting=true;
            }
            if(q.Buttons.Count==0 || offer && !possible) return false;
            Open=q; cooldown[raw]=now+3600;
            return true;
        }
        private sealed class Request
        {
            internal int[] Targets;
            internal Func<int,bool> ValidTarget;
            internal string Cue,Topic,Fact;
            internal int Priority,Item,Place;
            internal float Pause,Due,Expires,Hold;
            internal bool Radio;
            internal CompanionLines.Values V;
            internal Func<bool> True;
        }
        private sealed class Bag
        {
            internal readonly List<string> Left=new List<string>();
            internal string Last;
        }
        private readonly System.Random rng=new System.Random(Guid.NewGuid().GetHashCode());
        private readonly Dictionary<string,Bag> bags=new Dictionary<string,Bag>();
        private readonly Dictionary<string,float> cooldown=new Dictionary<string,float>();
        private readonly List<Request> queue=new List<Request>();
        private readonly List<string> recent=new List<string>(25);
        private float now,next,last=-1000,until,start;
        private string speech;
        private bool answering;
        internal bool HasAnswer { get { return answering; } }
        private Watch w;
        internal string Description { get { return w==null ? "" : w.Description; } }
        internal int Percent { get { return w==null ? 0 : w.Progress; } }
        internal int Steps { get { return w==null ? 0 : w.Steps; } }
        internal static readonly string[] Goals={"sphere","factory","research","supply"};

        private string Choose(string key,CompanionLines.Values v,bool human)
        {
            var lines=CompanionLines.Find(ref key);
            if(lines==null) return null;
            Bag bag;
            if(!bags.TryGetValue(key,out bag)) bags[key]=bag=new Bag();
            // Discard unusable leftovers before deciding if the bag needs refilling.
            // A different request may have fewer values than the previous one.
            for(int i=bag.Left.Count-1;i>=0;i--)
                if(CompanionLines.Format(bag.Left[i],v)==null) bag.Left.RemoveAt(i);
            bool refill=bag.Left.Count>0;
            for(int attempt=0;attempt<2;attempt++)
            {
                if(bag.Left.Count==0)
                {
                    bag.Left.AddRange(lines);
                    for(int j=bag.Left.Count-1;j>0;j--)
                    {
                        int k=rng.Next(j+1);
                        string tmp=bag.Left[j]; bag.Left[j]=bag.Left[k]; bag.Left[k]=tmp;
                    }
                }
                for(int pass=0;pass<2;pass++)
                for(int i=bag.Left.Count-1;i>=0;i--)
                {
                    string line=bag.Left[i];
                    string text=CompanionLines.Format(line,v);
                    if(text==null) { bag.Left.RemoveAt(i); continue; }
                    if(pass==0 && (bag.Last==line || !human && recent.Contains(text))) continue;
                    if(pass==1 && bag.Last==line && i>0) continue;
                    if(!Eligible(line,v))
                    {
                        if(quoting) return null;
                        bag.Left.RemoveAt(i); continue;
                    }
                    bag.Last=line;
                    bag.Left.RemoveAt(i);
                    return line;
                }
                if(!refill || bag.Left.Count>0) break;
            }
            return null;
        }
        private static bool Starts(string key,string prefix) { return key.StartsWith(prefix,StringComparison.Ordinal); }
        private static Request Rule(string key)
        {
            var r=new Request { Cue=key,Priority=45,Pause=45,Expires=24 };
            string group=key.Split(new char[]{'.'})[0];
            switch(group)
            {
                case "hint": r.Priority=56; r.Radio=true; r.Pause=180; r.Expires=12; break;
                case "home": case "slot": case "joint": r.Priority=61; r.Radio=true; r.Pause=120; r.Expires=24; break;
                case "visit": r.Priority=52; r.Radio=true; r.Pause=120; r.Expires=15; break;
                case "shared": r.Priority=60; r.Radio=true; r.Pause=180; r.Expires=30; break;
                case "capacity": r.Priority=65; r.Radio=true; r.Pause=120; r.Expires=60; break;
                case "calendar": r.Priority=6; r.Pause=86400; r.Expires=2; break;
                case "session": r.Priority=50; r.Radio=true; r.Pause=1800; r.Expires=30; break;
                case "say": r.Priority=90; r.Pause=0; r.Radio=true; break;
                case "order": r.Priority=80; r.Pause=Starts(key,"order.done.") ? 10 : 0; r.Radio=true; break;
                case "take": case "put": r.Priority=45; r.Pause=30; break;
                case "coop": r.Priority=45; r.Pause=30; r.Radio=key=="coop.station" || key=="coop.tail" || key=="coop.release"; break;
                case "repair": r.Priority=55; r.Pause=30; r.Radio=true; break;
                case "hand":
                    r.Priority=key=="hand.over" ? 60 : 82; r.Pause=8; r.Radio=key!="hand.over"; break;
                case "bag": case "save": r.Priority=88; r.Pause=120; r.Radio=true; break;
                case "launch":
                    r.Priority=key=="launch.wait" ? 80 : 65; r.Pause=60; r.Expires=90; r.Radio=true; break;
                case "power": case "fuel": case "enemy": case "vein": case "error": case "stalled":
                    r.Priority=key=="power.build" ? 55 : key=="stalled" ? 50 : 85; r.Radio=true; r.Pause=5; break;
                case "work": r.Priority=25; r.Pause=120; break;
                case "idle": r.Radio=key=="idle.gas"; r.Priority=5; r.Pause=key=="idle.long" ? 7200 : 240; r.Expires=2; break;
                case "meet": case "near": case "walk": r.Priority=50; r.Radio=key=="meet.away"; break;
                case "fly": case "tech": case "cube":
                    r.Priority=key=="fly.space" ? 10 : 60; r.Radio=true; r.Pause=10; r.Expires=60; break;
                case "first": case "count": case "rate": case "hours": case "sphere":
                    r.Priority=65; r.Radio=true; r.Pause=0; r.Expires=120; break;
                case "player":
                    if(key=="player.upgrades.mine" || key=="player.changes.mine" || key=="player.changes.one")
                    { r.Priority=50; r.Radio=true; r.Pause=30; }
                    else if(key=="player.energy" || key=="player.hp" || key=="player.dead" || key=="player.respawn")
                    { r.Priority=85; r.Radio=true; r.Pause=5; }
                    else if(Starts(key,"player.leave") || Starts(key,"player.return") || Starts(key,"player.arrive") ||
                        key=="player.star" || key=="player.warp")
                    { r.Priority=60; r.Radio=true; r.Pause=8; }
                    else if(key=="player.jump" || key=="player.flyby" || key=="player.far" || key=="player.idle" || key=="player.back")
                    { r.Priority=key=="player.far" ? 15 : 50; r.Radio=key=="player.far"; }
                    break;
                case "stuck": r.Priority=76; r.Radio=true; r.Pause=60; break;
                case "belt": case "ground": r.Priority=55; r.Radio=true; r.Pause=30; break;
                case "bench": case "trip": case "mine": case "ships": case "skip": case "ice": case "fireice": case "solar":
                    r.Radio=true; r.Priority=key=="bench.none" ? 55 : 46; r.Pause=60; r.Expires=30; break;
                case "ore": r.Radio=true; r.Priority=82; r.Pause=180; break;
                case "made": r.Radio=true; r.Priority=55; r.Pause=60; r.Expires=45; break;
                case "sky": r.Priority=20; r.Pause=600; r.Expires=12; break;
                case "recall": r.Priority=15; r.Pause=900; r.Expires=10; break;
                case "give": r.Priority=82; r.Radio=true; r.Pause=3; break;
                case "escort": r.Priority=82; r.Radio=true; r.Pause=0; break;
                case "ask": r.Radio=key=="ask.item.far"; r.Pause=180; break;
            }
            if(group=="help" || Starts(key,"repair.keep.")) { r.Radio=true; r.Priority=90; r.Pause=0; r.Expires=180; }
            if(key=="import.leave" || key=="import.landed" || key=="import.fetch" || key=="import.reserve" || key=="import.moved") { r.Radio=true; r.Priority=65; r.Pause=5; r.Expires=60; }
            if(key=="bench.hand") { r.Priority=81; r.Pause=600; r.Radio=false; }
            if(key=="launch.stuck") r.Pause=1800;
            if(key=="link.lost") { r.Priority=67; r.Pause=180; r.Expires=30; }
            if(key=="power.cold") { r.Priority=86; r.Pause=300; r.Expires=30; }
            if(key=="meet.days") { r.Radio=true; r.Pause=3600; }
            if(key=="shared.power") { r.Priority=85; r.Pause=5; }
            if(key=="work.wait" || key=="work.stopped" || key=="work.room" || key=="work.clear")
            { r.Priority=50; r.Radio=true; r.Pause=300; }
            return r;
        }
        private bool Allowed(Request r)
        {
            return r.Topic!=null || Setting!=Amount.Off && (Setting!=Amount.Little || r.Priority>=40);
        }
        private void Post(string cue,int item=0,int? count=null,string name=null,Func<bool> valid=null,
            float delay=0,int place=0,bool sum=false,string topic=null)
        {
            if(string.IsNullOrEmpty(cue)) return;
            var r=Rule(cue);
            if(topic=="joke") { r.Radio=true; r.Priority=90; r.Pause=240; r.Expires=24; }
            r.Topic=topic;
            if(!Allowed(r)) return;
            r.Due=now+delay; r.Expires+=r.Due; r.True=valid; r.Place=place; r.Item=item;
            r.V.N=count; r.V.What=name;
            // Apply the long pause only once a fact was actually spoken.
            // The normal short per-cue pause still spaces different items.
            int subject=item>0 ? item : place;
            if(subject>0 && (sum || cue=="ore.short" || Starts(cue,"order.done.") || cue=="tech.changed"))
                r.Fact=cue+"/"+subject;
            if(Starts(cue,"order.") && !Starts(cue,"order.done.") && cue!="order.delivered")
                queue.RemoveAll(old=>Starts(old.Cue,"order.") && !Starts(old.Cue,"order.done.") && old.Cue!="order.delivered");
            if(cue=="take.again")
                for(int i=queue.Count-1;i>=0;i--)
                {
                    var prior=queue[i];
                    if(prior.Cue=="take.player" && prior.Item==item && prior.Place==place && prior.Due>=now)
                    { r.V.N=(r.V.N??0)+(prior.V.N??0); queue.RemoveAt(i); }
                }
            if(Starts(cue,"tech.") || cue=="tech" || cue=="order.research") r.V.Tech=name;
            if(Starts(cue,"fly.") || Starts(cue,"player.leave") || Starts(cue,"player.arrive")) r.V.Planet=name;
            if(cue=="player.star") r.V.Star=name;
            for(int i=queue.Count-1;i>=0;i--)
            {
                var old=queue[i];
                if(old.Cue!=cue || old.Item!=item || old.Place!=place || old.V.What!=name || topic!=null || old.Topic!=null) continue;
                if(sum && now<=old.Due) { old.V.N=(old.V.N??0)+(count??1); return; }
                if(!sum && cue!="rate") queue.RemoveAt(i);
            }
            if(queue.Count>=128)
            {
                int low=0;
                for(int i=1;i<queue.Count;i++) if(queue[i].Priority<queue[low].Priority) low=i;
                if(queue[low].Priority>r.Priority) return;
                queue.RemoveAt(low);
            }
            queue.Add(r);
        }
        private void Record(string text,bool human)
        {
            if(Log.Count>=60) Log.RemoveAt(0);
            Log.Add(new Said { Text=text,Human=human,Tick=GameMain.gameTick,At=now });
            if(human) return;
            if(recent.Count==25) recent.RemoveAt(0);
            recent.Add(text);
            last=now; speech=text; until=now+Math.Min(9,Math.Max(3.5f,2.5f+.07f*text.Length));
        }
        private void Speak()
        {
            if(reaction!=null) return;
            float gap=Setting==Amount.Much ? 6 : Setting==Amount.Little ? 40 : 14;
            for(int i=queue.Count-1;i>=0;i--)
            {
                var r=queue[i];
                float ready;
                if(!Allowed(r) || r.Expires<now || r.True!=null && !r.True() || !w.Valid(r) ||
                    r.Fact!=null && cooldown.TryGetValue(r.Fact,out ready) && now<ready) queue.RemoveAt(i);
            }
            while(queue.Count>0)
            {
                Request best=null;
                foreach(var r in queue)
                {
                    float ready;
                    if(now<r.Due || now-last<1.5f || r.Priority<80 && (now<until || now-last<gap) ||
                        !r.Radio && !w.Around && !(Setting==Amount.Much && (r.Cue=="work" || Starts(r.Cue,"work."))) ||
                        r.Topic==null && cooldown.TryGetValue(r.Cue=="take.player" && r.V.N>=200 ? "take.player.big" : r.Cue,out ready) && now<ready ||
                        best!=null && best.Priority>=r.Priority) continue;
                    best=r;
                }
                if(best==null) return;
                queue.Remove(best);
                w.Refresh(best);
                if(best.Topic!=null) w.Answer(best);
                string key=best.Cue;
                if(key=="take.player" && best.V.N>=200) key="take.player.big";
                var v=best.V;
                if(best.Item>0 && key!="tech.changed" && key!="order.done.research") v.Item=CompanionActivity.ItemName(best.Item);
                if(best.Place>0 && (Starts(key,"repair.") || key=="coop.power" || key=="player.upgrades.mine" ||
                    key=="player.changes.mine")) v.What=CompanionActivity.ItemName(best.Place);
                if(v.What==null && key!="recall.give" && key!="hint.box") v.What=v.Item ?? (key=="coop.power" ? "공장" : null);
                if(v.Planet==null) v.Planet=best.Place==0 ? w.PlanetName : w.PlanetAt(best.Place);
                string raw;
                choosing=best; quoting=false;
                try { raw=Choose(key,v,false); }
                finally { choosing=null; }
                bool wait=raw==null && quoting;
                quoting=false;
                if(wait)
                {
                    // Ask in a moment, when it is clear whether it can be done.
                    if(best.Hold==0) best.Hold=now+6;
                    best.Due=now+.25f; best.Expires=Math.Max(best.Expires,best.Hold+2);
                    queue.Add(best);
                    continue;
                }
                string line=raw==null ? null : CompanionLines.Format(raw,v);
                if(line==null) continue;
                answering=best.Topic!=null;
                Record(line,false);
                if(Showing) until=now+15;
                cooldown[key]=now+best.Pause;
                if(key=="work.stuck" || key=="stalled" || Starts(key,"stuck."))
                {
                    queue.RemoveAll(r=>r.Cue=="work.stuck" || r.Cue=="stalled");
                    cooldown["work.stuck"]=cooldown["stalled"]=now+120;
                }
                if(key=="session.tally" || key=="session.save")
                    cooldown["session.tally"]=cooldown["session.save"]=now+1800;
                if(key=="give.thanks" || key=="give.needed") w.Gift(best.Item);
                if(Starts(key,"visit.") || Starts(key,"shared.") || Starts(key,"calendar.") ||
                    Starts(key,"capacity.") || Starts(key,"session.") || key=="meet.days" || key=="recall.give" || key=="trip.skip" ||
                    Starts(key,"hint.") || Starts(key,"joint.") || Starts(key,"home.") || Starts(key,"slot.") ||
                    Starts(key,"stuck.") || Starts(key,"belt.long.") || key=="bench.hand" || key=="ground.given" ||
                    key=="repair.refused" || Starts(key,"save.") || Starts(key,"launch.") || key=="repair.wait" || key=="coop.release" ||
                    best.Topic=="result" || key=="say.progress.done" || key=="order.delivered" || key=="tech.changed")
                    Debug.Log("DSP Layout Planner site search: voice "+key+" item="+best.Item+" n="+v.N+" planet="+best.Place);
                if(best.Fact!=null) cooldown[best.Fact]=now+600;
                w.Spoken(key);
                return;
            }
        }
        private string giftStatus;
        private int given;
        internal int Remaining(Companion npc)
        {
            return Math.Max(0,npc.Missing-(object.ReferenceEquals(giftStatus,npc.Status) ? given : 0));
        }
        internal void Given(Companion npc,int count)
        {
            given=npc.Missing-Remaining(npc)+count;
            giftStatus=npc.Status;
        }
        private int daysAway;
        private static int RecordAge()
        {
            try
            {
                // ClearWorld calls Reset inside CampaignSave.Deliver, before the thread-local path is cleared.
                var field=typeof(CampaignSave).GetField("reading",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
                string path=field==null ? null : field.GetValue(null) as string;
                if(!string.IsNullOrEmpty(path))
                {
                    var stamp=System.IO.File.GetLastWriteTimeUtc(path);
                    if(stamp.Year>1601) return (DateTime.UtcNow-stamp).Days;
                }
            }
            catch(Exception) { }
            return 0;
        }
        internal void Greet(Companion npc)
        {
            if(Paused) return;
            try
            {
                if(daysAway>=2) { Post("meet.days",count:daysAway,delay:4); daysAway=0; return; }
                bool away=npc.Offscreen || npc.World.localPlanet==null || npc.World.localPlanet.id!=npc.Planet;
                Post(away ? "meet.away" : "meet.load",delay:4,valid:()=>away==(npc.Offscreen ||
                    npc.World.localPlanet==null || npc.World.localPlanet.id!=npc.Planet));
            }
            catch(Exception ex) { Fail(ex); }
        }
        internal void Say(string cue,int item=0,int count=0,string name=null)
        {
            if(Paused) return;
            try { Post(cue,item,count==0 ? (int?)null : count,name); }
            catch(Exception ex) { Fail(ex); }
        }
        private string previousTopic;
        private float askedAt;
        internal bool Force(string key,int item,int count,float time)
        {
            if(w==null) return false;
            now=time;
            var request=Rule(key);
            request.Item=item; request.V.N=count; request.V.Item=CompanionActivity.ItemName(item);
            request.V.Planet=w.PlanetName; request.V.What=request.V.Item;
            w.FillTest(request);
            request.V.Item=CompanionActivity.ItemName(request.Item);
            if(request.V.What==null) request.V.What=request.V.Item;
            string raw;
            choosing=request; quoting=false;
            try
            {
                raw=null;
                var group=CompanionLines.Find(ref key);
                if(group!=null)
                    foreach(string candidate in group)
                        if(CompanionLines.Answers(candidate)!=null && CompanionLines.Format(candidate,request.V)!=null &&
                            Eligible(candidate,request.V)) { raw=candidate; break; }
                if(raw==null) raw=Choose(key,request.V,false);
            }
            finally { choosing=null; }
            if(raw==null) return false;
            answering=true;
            Record(CompanionLines.Format(raw,request.V),false);
            if(Showing) until=now+15;
            return true;
        }
        internal void Command(string topic,string reason,float time)
        {
            now=time;
            string raw=Choose("me."+topic,new CompanionLines.Values(),true);
            if(raw!=null) Record(CompanionLines.Format(raw,new CompanionLines.Values()),true);
            Post(reason==null ? "say."+topic : "say.cannot.come",name:reason,delay:.8f,topic:"command");
        }
        internal void Ask(Companion npc,string topic,float now)
        {
            if(Paused || npc==null) return;
            try
            {
                this.now=now;
                string words=Choose("me."+topic,new CompanionLines.Values(),true);
                if(words==null) return;
                Record(CompanionLines.Format(words,new CompanionLines.Values()),true);
                string reply=topic=="joke" ? "idle.joke" : topic=="help" ? "say.help.free" : topic=="go" && npc.Running ? "say.busy" :
                    topic=="rest" && !npc.Running ? "say.resting" : "say."+topic;
                if(previousTopic==topic && now-askedAt<=15 && topic!="go" && topic!="rest" && topic!="help" && topic!="time" && topic!="joke") reply="say.again."+topic;
                previousTopic=topic; askedAt=now;
                Post(reply,delay:.8f,topic:topic);
            }
            catch(Exception ex) { Fail(ex); }
        }
        internal string Current(float now,out float alpha)
        {
            alpha=0;
            try
            {
                if(Paused || Setting==Amount.Off && !answering || speech==null || now>=until || now<last) return null;
                alpha=Math.Min(1,Math.Min((now-last)/.15f,(until-now)/.6f));
                return speech;
            }
            catch(Exception ex) { Fail(ex); return null; }
        }
        internal void Reset()
        {
            try
            {
                CompanionNews.Listening=false;
                CompanionNews.Clear();
                if(w!=null) w.Detach();
                daysAway=RecordAge();
                previousTopic=null;
                giftStatus=null; given=0;
                w=null; next=now=until=0; last=-1000; speech=null;
                Open=null; reaction=null; choosing=null; queue.Clear(); recent.Clear(); cooldown.Clear(); bags.Clear(); Log.Clear();
            }
            catch(Exception ex) { Fail(ex); }
        }
        internal void Observe(Companion npc,float now)
        {
            if(Paused || npc==null || npc.World==null || npc.World.mainPlayer==null || now<next) return;
            try
            {
                if(w!=null && npc!=w.Npc) Reset();
                this.now=now; next=now+.25f;
                if(w==null)
                {
                    start=now; last=now-100;
                    w=new Watch(this,npc);
                    w.Attach();
                }
                w.Sample();
                Speak();
            }
            catch(Exception ex) { Fail(ex); }
        }

        // All event subscriptions, baselines and timers live for one worker only.
        private sealed class Watch
        {
            private readonly CompanionVoice v;
            internal readonly Companion Npc;
            private readonly GameData game;
            private readonly int home;
            private readonly long joined;
            private bool dated,metAway;
            private int arrival,minerProbe,stationProbe;
            private float checkUntil;
            private sealed class Delivery
            {
                internal PlanetFactory Factory;
                internal int Lab,Index,Before,Hand,Tech;
                internal int[] Served;
                internal float Until;
            }
            private Delivery delivery;
            [HarmonyLib.HarmonyPatch(typeof(UILabWindow),"OnItemButtonClick")]
            private static class LabDelivery
            {
                private static void Prefix(UILabWindow __instance,int index,PlanetFactory ___factory,Player ___player,out Delivery __state)
                {
                    __state=null;
                    try
                    {
                        var w=listener;
                        if(w==null || ___player==null || ___player!=w.human || ___factory==null || ___factory!=w.local ||
                            index<0 || index>=6 || ___player.inhandItemId!=6001+index || ___player.inhandItemCount<=0) return;
                        var sys=___factory.factorySystem;
                        int id=__instance.labId;
                        if(sys==null || sys.labPool==null || id<=0 || id>=sys.labPool.Length) return;
                        var lab=sys.labPool[id];
                        if(lab.id!=id || !lab.researchMode || lab.techId<=0 || lab.techId!=w.tech || lab.replicating ||
                            lab.matrixServed==null || index>=lab.matrixServed.Length || LabComponent.matrixPoints==null ||
                            index>=LabComponent.matrixPoints.Length || lab.matrixServed[index]>=LabComponent.matrixPoints[index]) return;
                        __state=new Delivery { Factory=___factory,Lab=id,Index=index,Before=lab.matrixServed[index],
                            Served=lab.matrixServed,Hand=___player.inhandItemCount,Tech=lab.techId,Until=w.t+15 };
                    }
                    catch(Exception) { }
                }
                private static void Postfix(Delivery __state,Player ___player)
                {
                    try
                    {
                        var w=listener;
                        if(w==null || __state==null || ___player==null || w.human!=___player) return;
                        int moved=__state.Hand-___player.inhandItemCount;
                        if(moved>0 && __state.Served[__state.Index]-__state.Before==3600*moved) w.delivery=__state;
                    }
                    catch(Exception) { }
                }
            }
            private void CheckDelivery()
            {
                var d=delivery;
                if(d==null) return;
                var sys=local==null ? null : local.factorySystem;
                if(t>d.Until || local!=d.Factory || tech!=d.Tech || sys==null || sys.labPool==null || d.Lab>=sys.labPool.Length)
                { delivery=null; return; }
                var lab=sys.labPool[d.Lab];
                if(lab.id!=d.Lab || lab.matrixServed!=d.Served || lab.techId!=d.Tech || !lab.researchMode)
                { delivery=null; return; }
                if(!lab.replicating) return;
                delivery=null;
                v.Post("shared.cube",6001+d.Index,place:local.planetId);
            }
            private static Watch listener;
            private HarmonyLib.Harmony hooks;
            private long pausedAt;
            private int resumed,saved;

            [HarmonyLib.HarmonyPatch(typeof(GameSave),"SaveCurrentGame")]
            private static class Manual
            {
                private static void Postfix(string saveName,bool __result)
                {
                    try
                    {
                        var w=listener;
                        if(__result && w!=null && w.game==GameMain.data && !string.IsNullOrEmpty(saveName) &&
                            !Starts(saveName,"_autosave_") && saveName!=GameSave.LastExit)
                            System.Threading.Interlocked.Exchange(ref w.saved,1);
                    }
                    catch(Exception) { }
                }
            }
            [HarmonyLib.HarmonyPatch(typeof(GameMain),"Pause")]
            private static class PauseClock
            {
                private static void Postfix()
                {
                    try
                    {
                        var w=listener;
                        if(w!=null && GameMain.isPaused && w.pausedAt==0) w.pausedAt=DateTime.UtcNow.Ticks;
                    }
                    catch(Exception) { }
                }
            }
            [HarmonyLib.HarmonyPatch(typeof(GameMain),"Resume")]
            private static class ResumeClock
            {
                private static void Postfix()
                {
                    try
                    {
                        var w=listener;
                        if(w==null || w.pausedAt==0 || GameMain.isPaused) return;
                        if(DateTime.UtcNow.Ticks-w.pausedAt>TimeSpan.TicksPerMinute*5)
                            System.Threading.Interlocked.Exchange(ref w.resumed,1);
                        w.pausedAt=0;
                    }
                    catch(Exception) { }
                }
            }
            private float t { get { return v.now; } }
            private Player human,body;
            private PlanetData planet,previousPlanet,previousHuman;
            private StarData star;
            private PlanetFactory local,factory;
            private float distance;
            internal bool Around { get { return distance<80; } }
            internal string Description,PlanetName;
            internal int Progress,Steps;
            private string kind,material,hudKind,hudItem,hudLine;
            private bool initial=true,finished,firstFlight,firstLeave,warp;
            private RemoteProject.TripView flight,returning;
            private int built,awayBuilt,reported;
            internal Watch(CompanionVoice voice,Companion npc)
            {
                v=voice; Npc=npc; game=npc.World; home=npc.Planet; joined=GameMain.gameTick;
            }
            internal string PlanetAt(int id)
            {
                var p=game.galaxy==null ? null : game.galaxy.PlanetById(id);
                return p==null ? null : p.displayName;
            }
            private static string Kind(PrefabDesc d)
            {
                if(d==null) return "other";
                if(d.isBelt) return "belt";
                if(d.isInserter) return "sorter";
                if(d.isStation) return "station";
                if(d.isLab) return "lab";
                if(d.isTurret) return "turret";
                if(d.minerType!=EMinerType.None) return "miner";
                if(d.isSilo || d.isEjector) return "launcher";
                if(d.isStorage || d.isTank) return "storage";
                if(d.isPowerNode || d.isPowerGen || d.isAccumulator || d.isPowerExchanger) return "power";
                if(d.isAssembler) return d.assemblerRecipeType==ERecipeType.Smelt ? "smelter" :
                    d.assemblerRecipeType==ERecipeType.Chemical ? "chem" : "assembler";
                return "other";
            }
            private readonly HashSet<string> first=new HashSet<string>();
            private readonly Dictionary<string,float> placed=new Dictionary<string,float>();
            private readonly HashSet<long> ownedGhosts=new HashSet<long>();
            private static long Key(int p,int id) { return ((long)p<<32)+(uint)id; }
            internal void Attach()
            {
                if(game.history!=null)
                {
                    // History survives demolition, unlike the current entity pool.
                    if(game.history.featureKeys!=null)
                        foreach(int id in game.history.featureKeys)
                        {
                            var item=id>0 && id<1000000 ? LDB.items.Select(id) : null;
                            if(item!=null && item.CanBuild) Mark(item,false);
                        }
                    game.history.onTechUnlocked+=Unlock;
                }
                PlanetFactory.onFactoryBuildEntity+=Build;
                PlanetFactory.beforeFactoryKillEntity+=Killed;
                try
                {
                    listener=this;
                    hooks=new HarmonyLib.Harmony("local.dsp.companion.voice");
                    hooks.PatchAll(typeof(Manual));
                    hooks.PatchAll(typeof(PauseClock));
                    hooks.PatchAll(typeof(ResumeClock));
                    hooks.PatchAll(typeof(LabDelivery));
                    hooks.PatchAll(typeof(Craft));
                }
                catch(Exception ex) { Debug.LogWarning(ex); }
            }
            internal void Detach()
            {
                PlanetFactory.onFactoryBuildEntity-=Build;
                PlanetFactory.beforeFactoryKillEntity-=Killed;
                if(listener==this) listener=null;
                try { if(hooks!=null) hooks.UnpatchSelf(); } catch(Exception) { }
                if(game.history!=null) game.history.onTechUnlocked-=Unlock;
                if(local!=null) { local.onPrebuildChange-=Ghost; local.onUpgrade-=Upgrade; local.beforeDismantle-=LocalRemove; }
            }
            // An ID alone cannot confirm a recipe in a different game data set.
            private static readonly Dictionary<int,int> productsByTech=new Dictionary<int,int> {
                {1001,2203},{1002,6001},{1101,2202},{1102,2308},{1103,1120},{1104,1114},{1111,6002},
                {1120,2306},{1121,2309},{1122,1117},{1123,1118},{1124,6003},{1125,1126},{1126,1119},
                {1131,1123},{1132,1124},{1134,2314},{1142,2310},{1143,1127},{1144,2210},
                {1151,1141},{1152,1142},{1153,1143},{1201,2303},{1202,2304},{1203,2305},
                {1302,1303},{1303,1305},{1304,2316},{1311,1302},{1312,6004},{1401,2302},{1402,1109},
                {1403,1112},{1411,1103},{1412,2204},{1413,1106},{1414,1107},{1415,1131},{1416,2211},{1417,2315},
                {1501,2205},{1502,1404},{1503,1501},{1504,2208},{1506,1122},{1507,6006},{1511,2206},
                {1512,2209},{1513,2213},{1521,1502},{1522,2312},{1601,2001},{1602,2020},{1603,2002},
                {1604,2103},{1605,2104},{1606,2105},{1607,2040},{1608,2107},{1702,1204},{1704,1210},
                {1705,6005},{1711,1205},{1712,2212},{1801,3001}
            };
            private static bool MatchesTech(TechProto proto)
            {
                int expected;
                if(!productsByTech.TryGetValue(proto.ID,out expected)) return true;
                if(proto.UnlockRecipes==null || LDB.recipes==null) return false;
                foreach(int recipe in proto.UnlockRecipes)
                {
                    var r=LDB.recipes.Select(recipe);
                    if(r!=null && r.Results!=null && Array.IndexOf(r.Results,expected)>=0) return true;
                }
                return false;
            }
            private void Unlock(int id,int level,bool direct)
            {
                if(Paused) return;
                try
                {
                    var tech=LDB.techs==null ? null : LDB.techs.Select(id);
                    if(tech!=null) v.Post(MatchesTech(tech) ? "tech."+id : "tech",name:tech.name);
                }
                catch(Exception ex) { Fail(ex); }
            }
            private void Mark(ItemProto item,bool announce)
            {
                var d=item.prefabDesc;
                string k=Kind(d);
                if(first.Add(k) && announce) v.Post("first."+k,item.ID);
                if(d!=null && d.isStellarStation && first.Add("stellar") && announce) v.Post("first.stellar",item.ID);
                if(d!=null && d.gammaRayReceiver && first.Add("ray") && announce) v.Post("first.ray",item.ID);
            }
            private sealed class Batch { internal int Total,Left; internal float Last; internal bool Large,Cancelled,Blueprint,Told;
                internal long Created,Until;
                internal readonly Dictionary<int,List<int>> Pending=new Dictionary<int,List<int>>();
                internal readonly List<int> Machines=new List<int>();
            }
            private Batch wave;
            private readonly Queue<float> recentGhosts=new Queue<float>();
            private readonly Dictionary<long,Batch> ghosts=new Dictionary<long,Batch>();
            private readonly HashSet<long> removedGhosts=new HashSet<long>();
            private readonly Queue<float> removals=new Queue<float>(),theirs=new Queue<float>();
            private readonly Dictionary<int,Queue<float>> taken=new Dictionary<int,Queue<float>>();
            private int Hits(Queue<float> q,float window)
            {
                while(q.Count>0 && t-q.Peek()>window) q.Dequeue();
                q.Enqueue(t);
                return q.Count;
            }
            private void Ghost(int id,int change)
            {
                if(Paused || id<=0 || local==null || local.planet==null || local.prebuildPool==null || id>=local.prebuildPool.Length) return;
                try
                {
                    long key=Key(local.planetId,id);
                    if(change==-1)
                    {
                        if(CompanionConstruction.Owned(local,id)) ownedGhosts.Add(key);
                        removedGhosts.Add(key);
                        return;
                    }
                    if(change!=1) return;
                    Cancel(key);
                    if(CompanionConstruction.Owned(local,id)) { ownedGhosts.Add(key); return; }
                    ownedGhosts.Remove(key);
                    var ghost=local.prebuildPool[id];
                    if(ghost.isDestroyed) return;
                    var proto=LDB.items==null ? null : LDB.items.Select(ghost.protoId);
                    if(proto==null) return;
                    active=t;
                    if((wave==null || !wave.Large || t-wave.Last>3) && body!=null && body.planetData==local.planet && (body.position-ghost.pos).sqrMagnitude<900)
                        v.Post(v.rng.Next(5)==0 ? "player.build" : "player.build."+Kind(proto.prefabDesc),proto.ID,1,delay:3,sum:true);
                    bool paste=human.controller!=null && human.controller.actionBuild!=null &&
                        human.controller.actionBuild.blueprintMode==EBlueprintMode.Paste;
                    if(wave==null || t-wave.Last>3 || wave.Blueprint!=paste ||
                        paste && wave.Created!=GameMain.gameTick)
                    { wave=new Batch { Blueprint=paste }; recentGhosts.Clear(); }
                    wave.Total++; wave.Left++; wave.Last=t; activeBuild=t;
                    wave.Created=GameMain.gameTick;
                    if(ghost.itemRequired>0 && wave.Total<=160)
                    {
                        List<int> ids;
                        if(!wave.Pending.TryGetValue(proto.ID,out ids)) wave.Pending.Add(proto.ID,ids=new List<int>());
                        if(ids.Count<40) ids.Add(id);
                    }
                    ghosts[key]=wave;
                    if(Hits(recentGhosts,3)>=40 || wave.Large)
                    {
                        if(!wave.Large) v.queue.RemoveAll(r=>Starts(r.Cue,"player.build"));
                        wave.Large=true;
                        var b=wave;
                        v.Post("player.blueprint",count:b.Total,valid:()=>!b.Cancelled && b.Left>0,delay:2);
                    }
                }
                catch(Exception ex) { Fail(ex); }
            }
            private void Build(PlanetFactory f,int entity,int ghost)
            {
                if(Paused || f==null || f.gameData!=game) return;
                try
                {
                    long key=Key(f.planetId,ghost);
                    removedGhosts.Remove(key);
                    Batch b;
                    if(ghosts.TryGetValue(key,out b))
                    {
                        ghosts.Remove(key);
                        if(--b.Left==0 && b.Large && !b.Cancelled)
                            v.Post("player.blueprint.done",count:b.Total,valid:()=>b.Left==0,delay:3);
                    }
                    if(f.entityPool==null || entity<=0 || entity>=f.entityPool.Length || LDB.items==null) return;
                    var proto=LDB.items.Select(f.entityPool[entity].protoId);
                    if(proto==null) return;
                    Mark(proto,true);
                    bool own=ownedGhosts.Remove(key) || !FactoryStock.Foreign(f,entity);
                    if(!own)
                    {
                        bool assisted=AutomationActor.IsCompanion && f==local && (b!=null || Npc.Helping=="build");
                        if(assisted)
                        {
                            built++;
                            if(built==1 || built%25==0)
                                Debug.Log("DSP Layout Planner site search: help build credit entity="+entity+" companion="+built+" human="+humanBuilt);
                        }
                        if(b==null || f!=local || !FactoryStock.Foreign(f,entity)) return;
                        if(!assisted) humanBuilt++;
                        var e=f.entityPool[entity];
                        if(e.assemblerId>0 || e.labId>0)
                        {
                            if(b.Machines.Count<=64) b.Machines.Add(entity);
                        }
                        if(b.Left==0 && b.Blueprint && !b.Cancelled && b.Machines.Count>=2 && b.Machines.Count<=64)
                        { checkBatch=b; b.Until=GameMain.gameTick+108000; }
                        if(e.powerConId>0 || e.powerGenId>0 || e.storageId>0 || e.turretId>0 || e.assemblerId>0)
                            faults[entity]=new Fault { Id=entity,Proto=proto.ID,Built=GameMain.gameTick };
                        Connection(f,entity);
                        if(!assisted && !b.Large && Around && body!=null &&
                            (body.position-f.entityPool[entity].pos).sqrMagnitude<900)
                            NearbyBuild(proto,f.entityPool[entity].pos);
                        return;
                    }
                    if(b!=null) b.Cancelled=true;
                    built++;
                    string k=Kind(proto.prefabDesc);
                    float when;
                    if(!placed.TryGetValue(k,out when) || t-when>=360)
                        v.Post(v.rng.Next(5)==0 ? "work" : "work."+k,proto.ID,1,delay:2,sum:true);
                    placed[k]=t;
                    if(f==factory && powerState>0 && proto.prefabDesc!=null && proto.prefabDesc.isPowerGen)
                        v.Post("power.build",proto.ID,valid:()=>powerState>0);
                }
                catch(Exception ex) { Fail(ex); }
            }
            private int generator,shortGrid;
            private long priorCapacity;
            private float generatorAt;
            private void Connection(PlanetFactory f,int id)
            {
                var part=f.entityPool[id];
                if(part.id!=id) return;
                if(part.powerGenId>0 && f==factory && powerState>0 && largest>0)
                {
                    generator=id; generatorAt=t; shortGrid=largest; priorCapacity=capacity;
                }
                int ports=part.beltId>0 ? 4 : part.inserterId>0 ? 2 : 0;
                if(ports==0 || f.entityConnPool==null || id*16+ports>f.entityConnPool.Length || t<linkAt) return;
                for(int i=0;i<ports;i++)
                {
                    int other,slot; bool output;
                    f.ReadObjectConn(id,i,out output,out other,out slot);
                    if(other<=0 || other>=f.entityPool.Length || f.entityPool[other].id!=other ||
                        FactoryStock.Generation(f,other)<=0) continue;
                    linkAt=t+30;
                    v.Post("shared.link",part.protoId,place:f.planetId);
                    break;
                }
            }
            private float linkAt;
            // The global handler in ConstructionRecovery has already forgotten ownership.
            private void LocalRemove(int id) { Remove(local,id); }
            private void Remove(PlanetFactory f,int id)
            {
                if(Paused || f==null || f.gameData!=game || id<=0) return;
                try
                {
                    ForgetSite(f,id);
                    if(f==factory && generator==id) generator=0;
                    if(AutomationActor.IsCompanion || f.entityPool==null || id>=f.entityPool.Length) return;
                    if(FactoryStock.Generation(f,id)>0)
                    {
                        CompanionNews.Tell("player.removes.mine",f.entityPool[id].protoId,1,f.planetId);
                        return;
                    }
                    if(!FactoryStock.Foreign(f,id)) return;
                    active=t;
                    if(Hits(removals,10)>=20)
                    {
                        v.queue.RemoveAll(r=>r.Cue=="player.removes.own");
                        v.Post("player.clear",count:removals.Count,delay:2); removals.Clear();
                    }
                    else if(removals.Count>=5) v.Post("player.removes.own",count:removals.Count,delay:2);
                }
                catch(Exception ex) { Fail(ex); }
            }
            private void Killed(PlanetFactory f,int id)
            {
                if(Paused || f==null || f.gameData!=game || id<=0) return;
                try
                {
                    ForgetSite(f,id);
                    if(f==factory && generator==id) generator=0;
                    if(f==factory && Combat && f.entityPool!=null && id<f.entityPool.Length) v.Post("enemy.hit",f.entityPool[id].protoId,1,delay:1,sum:true);
                }
                catch(Exception ex) { Fail(ex); }
            }
            private void ForgetSite(PlanetFactory f,int id)
            {
                if(local!=f) return;
                faults.Remove(id);
                if(checkBatch!=null && checkBatch.Machines.Contains(id)) checkBatch=null;
                if(wave!=null && wave.Machines.Contains(id)) wave.Cancelled=true;
            }
            private void Cancel(long key)
            {
                if(!removedGhosts.Remove(key)) return;
                ownedGhosts.Remove(key);
                Batch b;
                if(ghosts.TryGetValue(key,out b)) { b.Cancelled=true; ghosts.Remove(key); }
            }
            private long supplyAt;
            private int supplyItem,supplyCount;
            private void News()
            {
                for(int i=0;i<64 && removedGhosts.Count>0;i++)
                {
                    var it=removedGhosts.GetEnumerator();
                    if(!it.MoveNext()) break;
                    Cancel(it.Current);
                }
                CompanionNews.Entry e;
                for(int j=0;j<64 && CompanionNews.Next(out e);j++)
                {
                    string cue=e.Cue;
                    if(Starts(cue,"help.") || Starts(cue,"repair.keep."))
                    {
                        // The result of the visit stays on screen first.
                        v.Post(cue,e.Item,e.Count,e.What,delay:cue=="help.return.build" ? 8 : 0,place:e.Place,topic:"result");
                        continue;
                    }
                    if(cue=="launch.layer") v.queue.RemoveAll(r=>Starts(r.Cue,"launch.") && r.Cue!="launch.stuck");
                    if(cue=="order.done.supply")
                    {
                        supplyAt=e.Tick; supplyItem=e.Item; supplyCount=e.Count;
                        v.queue.RemoveAll(r=>Starts(r.Cue,"hand.") && r.Item==e.Item);
                    }
                    if(cue=="order.back" && supplyAt==e.Tick && supplyItem>0)
                    {
                        v.queue.RemoveAll(r=>r.Cue=="order.done.supply");
                        v.Post("order.delivered",supplyItem,supplyCount);
                        supplyItem=0;
                        continue;
                    }
                    if(Starts(cue,"stuck."))
                    {
                        v.queue.RemoveAll(r=>r.Cue=="work.stuck" || r.Cue=="stalled" || Starts(r.Cue,"stuck."));
                        sameAt=changeAt=t; stuck=stalled=false;
                        v.Post(cue,e.Item);
                        continue;
                    }
                    if(cue=="power.spare")
                    {
                        v.Post(cue,count:e.Count);
                        continue;
                    }
                    if(cue=="bench.hand") v.queue.RemoveAll(r=>r.Cue=="bench.none");
                    if(cue=="ore.short" || cue=="bench.hand" || Starts(cue,"belt.long.") || cue=="ground.given")
                    {
                        v.Post(cue,e.Item,e.Count,place:e.Place);
                        continue;
                    }
                    if(cue=="fly.home" || cue=="fly.land")
                    {
                        // The goods can be booked in after the flight: an arrival is only announced while it is still true.
                        if(cue=="fly.land" && Npc.Trip==null && Npc.Body!=null && Npc.Body.planetId>0 && Npc.Body.planetId!=e.Place) continue;
                        v.Post(cue,e.Item,place:e.Place); continue;
                    }
                    if(cue=="tech.changed")
                    {
                        int id=e.Item>0 ? e.Item : game.history==null ? 0 : game.history.currentTech;
                        var study=id>0 && LDB.techs!=null ? LDB.techs.Select(id) : null;
                        if(study!=null) v.Post(cue,id,name:study.name,valid:()=>tech==id);
                        continue;
                    }
                    if(e.Item>0 && cue=="take.player") Remember("recall.take",e.Item);
                    if(e.Item>0 && cue=="put.box") Remember("recall.box",e.Item);
                    if(e.Item>0 && (cue=="put.box" || cue=="stock.refill" || cue=="hand.over"))
                        for(int i=0;i<memories.Length;i++)
                            if(memories[i].Cue=="recall.give" && memories[i].Item==e.Item)
                                memories[i].After=cue=="put.box" ? "상자에 넣었어" :
                                    cue=="stock.refill" ? "모자란 데에 채웠어" : "너한테 돌려줬어";
                    if(e.Item>0 && (cue=="coop.skip" || cue=="skip.row")) Remember("recall.skip",e.Item);
                    if(cue=="coop.station") Remember("recall.station",0);
                    if(cue=="repair.done") Remember("recall.repair",e.Place);
                    if(cue=="take.player")
                    {
                        Queue<float> q;
                        if(!taken.TryGetValue(e.Item,out q)) taken[e.Item]=q=new Queue<float>();
                        if(Hits(q,600)==3) { cue="take.again"; q.Clear(); }
                    }
                    if(cue=="player.removes.mine" && Hits(theirs,10)>=5)
                    {
                        v.queue.RemoveAll(r=>r.Cue=="player.removes.mine");
                        v.Post("player.removes.many",count:theirs.Count,delay:2,place:e.Place);
                        continue;
                    }
                    if(cue=="land.full") { v.Post(cue,e.Item,name:e.What); continue; }
                    bool immediate=Starts(cue,"vein.") || Starts(cue,"error") || Starts(cue,"order.") ||
                        Starts(cue,"hand.") || Starts(cue,"launch.") || cue=="bag.full" || Starts(cue,"save.");
                    v.Post(cue,e.Item,e.Count>0 ? e.Count : 1,delay:immediate ? 0 : 3,place:e.Place,sum:true);
                }
            }

            internal void Sample()
            {
                human=game.mainPlayer; body=Npc.Body;
                if(human==null) return;
                planet=body!=null && body.planetData!=null ? body.planetData : game.galaxy==null ? null : game.galaxy.PlanetById(Npc.Planet);
                factory=planet==null ? null : planet.factory;
                PlanetName=planet==null ? null : planet.displayName;
                distance=!Npc.Following && Npc.Trip==null && body!=null && planet!=null && body.planetData==human.planetData && !Npc.Offscreen ?
                    (body.position-human.position).magnitude : float.PositiveInfinity;
                if(local!=human.factory)
                {
                    survey=1; watchRecipe=0; checkBatch=null; markHint=null; duplicate=null;
                    faults=new Dictionary<int,Fault>(); shelves.Clear(); spare.Clear(); found.Clear();
                    if(local!=null) { local.onPrebuildChange-=Ghost; local.onUpgrade-=Upgrade; local.beforeDismantle-=LocalRemove; }
                    local=human.factory;
                    if(local!=null) { local.onPrebuildChange+=Ghost; local.onUpgrade+=Upgrade; local.beforeDismantle+=LocalRemove; }
                    belts.Clear(); lastProto=0; nearby.Clear();
                    wave=null; recentGhosts.Clear();
                }
                kind=CompanionActivity.Describe(Npc,out material);
                if(lastRaw!=Npc.Status) { lastRaw=Npc.Status; plain=CompanionLines.Plain(lastRaw); }
                if(material!=null && (material.Length>32 || material.Contains("Blocks") || material.Contains(" · ") ||
                    material.Contains("생산망") || material.Contains("event=") || material.Contains("/"))) material=null;
                Description=Npc.Running && !Npc.Finished && !Npc.Waiting && string.IsNullOrEmpty(Npc.RevampStatus) ? plain : null;
                if(kind=="craft" && material!=null && Npc.Body!=null && Npc.Body.mecha!=null)
                {
                    var forge=Npc.Body.mecha.forge;
                    var tasks=forge==null ? null : forge.tasks;
                    if(tasks!=null && tasks.Count>0 && tasks[0]!=null && LDB.recipes!=null)
                    {
                        var task=tasks[0];
                        var recipe=LDB.recipes.Select(task.recipeId);
                        if(recipe!=null && recipe.ResultCounts!=null && recipe.ResultCounts.Length>0)
                        {
                            long left=(long)task.count*recipe.ResultCounts[0];
                            if(left>0) Description=material+" 직접 만드는 중 · "+left.ToString("N0")+"개 남았어";
                        }
                    }
                }
                if(hudKind!=kind || hudItem!=material)
                {
                    hudKind=kind; hudItem=material;
                    var values=new CompanionLines.Values { Item=material,What=material };
                    string raw=v.Choose("now."+kind,values,false);
                    hudLine=raw==null ? null : CompanionLines.Format(raw,values);
                }
                if(Description==null) Description=hudLine ?? CompanionLines.Now(kind,material);
                if(planet!=previousPlanet)
                {
                    starved=saidStopped=false; blackout=night=storm=-1;
                    saidLow=saidOut=false;
                    generator=0;
                    powerState=0; lowAt=-1; scan=1; scanAt=0; badCount=missingMask=0; largest=0; gridCursor=1;
                    countMax=factory==null ? 0 : factory.entityCount;
                }
                if(System.Threading.Interlocked.Exchange(ref saved,0)!=0)
                {
                    if(GameMain.gameTick-joined>=216000 && humanBuilt>0 && built>0)
                        v.Post("session.tally",count:humanBuilt,name:built.ToString());
                    else v.Post("session.save");
                }
                if(System.Threading.Interlocked.Exchange(ref resumed,0)!=0) v.Post("session.resume");
                News();
                Inspect();
                Travel();
                Visit();
                Meetings();
                Safety();
                Research();
                CheckDelivery();
                Work();
                Milestones();
                Machines();
                Survey();
                Idle();
                if(!initial && !finished && Npc.Finished && (Npc.SphereOrder || Npc.Goal!=CompanionGoal.Automatic))
                {
                    string done="order.done."+Goals[(int)Npc.Goal];
                    if(!v.queue.Exists(r=>r.Cue==done)) v.Post(done,valid:()=>Npc.Finished);
                }
                finished=Npc.Finished;
                previousPlanet=planet; previousHuman=human.planetData;
                initial=false;
            }
            private static string Theme(PlanetData p)
            {
                if(p==null) return null;
                if(p.waterItemId==-1) return "lava";
                switch(p.type)
                {
                    case EPlanetType.Gas: return "gas";
                    case EPlanetType.Ice: return "ice";
                    case EPlanetType.Vocano: return null;
                    case EPlanetType.Ocean: return p.landPercent>.2f ? "green" : "ocean";
                    case EPlanetType.Desert: return p.windStrength<=0 ? "barren" : "desert";
                    default: return null;
                }
            }
            private readonly Dictionary<int,int> opened=new Dictionary<int,int>(),closed=new Dictionary<int,int>();
            private PlanetFactory inspected;
            private int window;
            private long generation;
            private static void Add(Dictionary<int,int> counts,int item,int count)
            {
                if(item<=0 || count<=0) return;
                int old;
                counts.TryGetValue(item,out old);
                counts[item]=old+count;
            }
            // Only on window transitions. Count slots of this one building, never the factory.
            private bool Snapshot(int entity,Dictionary<int,int> counts)
            {
                counts.Clear();
                var e=local.entityPool[entity];
                if(e.storageId>0)
                {
                    var pool=local.factoryStorage==null ? null : local.factoryStorage.storagePool;
                    var box=pool==null || e.storageId>=pool.Length ? null : pool[e.storageId];
                    if(box==null || box.id!=e.storageId || box.entityId!=entity || box.grids==null ||
                        box.size>box.grids.Length || box.size>256) return false;
                    for(int i=0;i<box.size;i++) Add(counts,box.grids[i].itemId,box.grids[i].count);
                    return true;
                }
                if(e.stationId>0)
                {
                    var pool=local.transport==null ? null : local.transport.stationPool;
                    var hub=pool==null || e.stationId>=pool.Length ? null : pool[e.stationId];
                    if(hub==null || hub.id!=e.stationId || hub.entityId!=entity || hub.storage==null || hub.storage.Length>32) return false;
                    foreach(var slot in hub.storage) Add(counts,slot.itemId,slot.count);
                    return true;
                }
                var machines=local.factorySystem==null ? null : local.factorySystem.assemblerPool;
                if(e.assemblerId<=0 || machines==null || e.assemblerId>=machines.Length) return false;
                var a=machines[e.assemblerId];
                var data=a.recipeExecuteData;
                if(a.entityId!=entity || a.id!=e.assemblerId || data==null || data.requires==null || data.products==null ||
                    a.served==null || a.produced==null || data.requires.Length>a.served.Length || data.products.Length>a.produced.Length) return false;
                for(int i=0;i<data.requires.Length;i++) Add(counts,data.requires[i],a.served[i]);
                for(int i=0;i<data.products.Length;i++) Add(counts,data.products[i],a.produced[i]);
                return true;
            }
            private int Window()
            {
                var ui=UIRoot.instance==null ? null : UIRoot.instance.uiGame;
                var action=human.controller==null ? null : human.controller.actionInspect;
                if(ui==null || action==null || action.inspectType!=EObjectType.None || local==null ||
                    local.entityPool==null || game.localPlanet==null || game.localPlanet.factory!=local) return 0;
                int id=action.inspectId;
                if(id<=0 || id>=local.entityPool.Length) return 0;
                var e=local.entityPool[id];
                if(e.id!=id) return 0;
                if(e.storageId>0 && ui.storageWindow!=null && ui.storageWindow.active && ui.storageWindow.storageId==e.storageId ||
                    e.stationId>0 && ui.stationWindow!=null && ui.stationWindow.active && ui.stationWindow.stationId==e.stationId ||
                    e.assemblerId>0 && ui.assemblerWindow!=null && ui.assemblerWindow.active && ui.assemblerWindow.assemblerId==e.assemblerId) return id;
                return 0;
            }
            private bool counted;
            private void Inspect()
            {
                int id=Window();
                if(window==id && local==inspected) return;
                if(window>0 && generation>0 && counted && local!=null && inspected==local &&
                    FactoryStock.Generation(local,window)==generation && Snapshot(window,closed))
                {
                    int item=0,delta=0;
                    foreach(var pair in opened)
                    {
                        int after;
                        closed.TryGetValue(pair.Key,out after);
                        int change=after-pair.Value;
                        if(Math.Abs(change)>Math.Abs(delta)) { item=pair.Key; delta=change; }
                    }
                    foreach(var pair in closed)
                        if(!opened.ContainsKey(pair.Key) && pair.Value>Math.Abs(delta)) { item=pair.Key; delta=pair.Value; }
                    if(item>0) v.Post(delta>0 ? "visit.more" : "visit.less",item,Math.Abs(delta),place:local.planetId);
                }
                inspected=local; window=id;
                generation=id>0 ? FactoryStock.Generation(local,id) : 0;
                if(generation<=0) return;
                counted=Snapshot(id,opened);
                long stamp=generation;
                var f=local;
                v.Post("visit.open",local.entityPool[id].protoId,valid:()=>window==id && inspected==f &&
                    FactoryStock.Generation(f,id)==stamp,place:f.planetId);
            }

            private void Visit()
            {
                var here=human.planetData;
                if(here==null) { arrival=0; return; }
                if(!metAway && here.id!=home && Around && body!=null && body.planetData==here && human.movementState==EMovementState.Walk && body.movementState==EMovementState.Walk)
                {
                    metAway=true;
                    v.Post("shared.away",place:here.id,valid:()=>Around && human.planetData==here);
                }
                if(!initial && previousHuman!=here && here.id!=home)
                {
                    arrival=here.id; minerProbe=stationProbe=1; checkUntil=t+20;
                }
                if(arrival!=here.id || t>checkUntil || local==null || local!=here.factory) return;
                // Probe one mine and one tower per sample during arrival, including restored worlds.
                var sys=local.factorySystem;
                var tr=local.transport;
                int id=0;
                if(sys!=null && sys.minerPool!=null && minerProbe<sys.minerCursor && minerProbe<sys.minerPool.Length)
                {
                    var m=sys.minerPool[minerProbe++];
                    if(m.id==minerProbe-1 && FactoryStock.Generation(local,m.entityId)>0) id=m.entityId;
                }
                if(id==0 && tr!=null && tr.stationPool!=null && stationProbe<tr.stationCursor && stationProbe<tr.stationPool.Length)
                {
                    var h=tr.stationPool[stationProbe++];
                    if(h!=null && h.id==stationProbe-1 && FactoryStock.Generation(local,h.entityId)>0) id=h.entityId;
                }
                if(id==0) return;
                arrival=0;
                var f=local;
                long stamp=FactoryStock.Generation(f,id);
                v.Post("shared.outpost",f.entityPool[id].protoId,place:here.id,
                    valid:()=>human.planetData==here && local==f && stamp>0 && FactoryStock.Generation(f,id)==stamp);
            }

            private float spaceSince,departed;
            private int awayFrom,followId;
            private bool EmptyFuel()
            {
                var m=human.mecha;
                return m!=null && m.reactorEnergy<=0 && Ready(m.reactorStorage) && m.reactorStorage.isEmpty;
            }
            private void Travel()
            {
                var here=human.planetData;
                var trip=Npc.Trip;
                var target=Npc.Destination;
                if(target!=null && followId!=target.id && Npc.FollowLeft>0)
                {
                    followId=target.id; spaceSince=t;
                    if(Npc.FollowShare<.02f)
                        v.Post(firstFlight ? "fly.go" : "fly.first",name:target.displayName,valid:()=>Npc.Destination==target);
                    firstFlight=true;
                }
                if(Npc.Running && target!=null) Description=target.displayName+"에 합류하는 중";
                if(target==null) followId=0;
                else if(Npc.FollowLeft>0 && t-spaceSince>90)
                { v.Post("fly.space",name:target.displayName,valid:()=>Npc.Destination==target); spaceSince=float.PositiveInfinity; }
                if(flight!=trip)
                {
                    returning=trip==null && flight!=null && flight.Returned ? flight : null;
                    flight=trip;
                    if(trip!=null)
                    {
                        spaceSince=t;
                        if(trip.TargetPlanet!=null && (!initial || trip.Share<.01f))
                            v.Post(firstFlight ? "fly.go" : "fly.first",trip.Purpose,name:trip.TargetPlanet.displayName,
                                valid:()=>Npc.Trip==trip && trip.Stage==0);
                        firstFlight=true;
                    }
                }
                // The paid clock can finish before Apply gets its terrain and
                // drone slots. News() has queued the actual placement first.
                if(returning!=null)
                {
                    if(Npc.Running && returning.ArrivalKnown)
                        v.Post("fly.home",name:PlanetName,valid:()=>Npc.Trip==null,delay:1);
                    if(!Npc.Running || returning.ArrivalKnown || returning.Interrupted) returning=null;
                }
                if(Npc.Running && trip!=null && trip.TargetPlanet!=null)
                    Description=trip.Stage==0 ? trip.TargetPlanet.displayName+"에 가고 있어" :
                        trip.Stage==1 ? trip.TargetPlanet.displayName+"에서 일하고 있어" : "돌아가는 중이야";
                if(trip!=null && trip.TargetPlanet!=null && t-spaceSince>90)
                { v.Post("fly.space",trip.Purpose,name:trip.TargetPlanet.displayName,valid:()=>Npc.Trip==trip); spaceSince=float.PositiveInfinity; }
                if(initial)
                {
                    firstLeave=here==null;
                    if(here==null || planet!=null && planet!=here) { awayFrom=home; departed=t; }
                }
                else
                {
                    if(previousHuman!=here)
                    {
                        if(previousHuman!=null)
                        {
                            if(awayFrom==0) { departed=t; awayBuilt=built; awayFrom=previousHuman.id; }
                            if(here==null && EmptyFuel() && human.mecha.coreEnergyCap>0)
                                v.Post("joint.fuel",count:(int)(100*Energy(human)),valid:()=>human.planetData==null && EmptyFuel());
                            else if(Npc.Running) v.Post(!Npc.HoldsBase ? "player.leaves.follow" : firstLeave ? "player.leaves" : "player.leaves.first",name:previousHuman.displayName,valid:()=>awayFrom!=0);
                            firstLeave=true;
                        }
                        if(here!=null && here.id==awayFrom)
                        {
                            awayFrom=0;
                            v.Post(t-departed<600 ? "player.returns" : "player.returns.long",count:built-awayBuilt,valid:()=>human.planetData==here);
                        }
                        else if(here!=null && (here.factory==null || here.factory.entityCount==0))
                        {
                            string k=Theme(here);
                            v.Post(k==null || v.rng.Next(5)==0 ? "player.arrives" : "player.arrives."+k,name:here.displayName,
                                valid:()=>human.planetData==here && (here.factory==null || here.factory.entityCount==0));
                        }
                    }
                    if(game.localStar!=null && star!=null && game.localStar!=star && planet!=null && planet.star!=game.localStar) v.Post("player.star",name:game.localStar.displayName);
                    if(human.warping && !warp) v.Post("player.warp");
                }
                if(game.localStar!=null) star=game.localStar;
                warp=human.warping;
            }
            private Vector3 humanPos,npcPos;
            private float apart=-1,close=-1,stay=-1,together=-1,active,jump;
            private bool near,flyby,farReady,idling,walking;
            private readonly Queue<float> visits=new Queue<float>(),jumps=new Queue<float>();
            private float Sun { get { return planet==null || body==null ? 0 : Vector3.Dot(body.position.normalized,planet.runtimeLocalSunDirection); } }
            private struct Memory
            {
                internal int Item,Planet;
                internal string Cue,After;
                internal float At;
            }
            private readonly Memory[] memories=new Memory[12];
            private int memoryIndex;
            private float giftCheck;
            private void Remember(string key,int item)
            {
                if(planet==null) return;
                for(int i=0;i<memories.Length;i++)
                    if(memories[i].Cue==key && memories[i].Planet==planet.id && memories[i].Item==item && t-memories[i].At<=900)
                    {
                        if(key=="recall.give") { memories[i].At=t; memories[i].After=null; }
                        return;
                    }
                memories[memoryIndex]=new Memory { Item=item,Planet=planet.id,Cue=key,At=t };
                memoryIndex=(memoryIndex+1)%memories.Length;
            }
            internal void Gift(int item)
            {
                if(item>0) Remember("recall.give",item);
            }
            private void Recall()
            {
                if(!Around || planet==null || v.queue.Count!=0 || t-v.last<45) return;
                for(int i=0;i<memories.Length;i++)
                {
                    var m=memories[i];
                    if(m.Cue==null || m.Planet!=planet.id || t-m.At<180 || t-m.At>900) continue;
                    if(m.Cue=="recall.give")
                    {
                        if(t<giftCheck) continue;
                        giftCheck=t+10;
                        if(body==null || !Ready(body.package) || body.package.GetItemCount(m.Item)!=0) continue;
                    }
                    memories[i]=new Memory();
                    v.Post(m.Cue,m.Item,name:m.After,place:m.Planet,valid:()=>Around && planet!=null && planet.id==m.Planet &&
                        (m.Cue!="recall.give" || body!=null && Ready(body.package) && body.package.GetItemCount(m.Item)==0));
                    break;
                }
            }

            private readonly Dictionary<string,int> nearby=new Dictionary<string,int>();
            private readonly Queue<float> belts=new Queue<float>();
            private int rowLength,lastProto;
            private Vector3 lastPlace,lastDelta;
            private void NearbyBuild(ItemProto proto,Vector3 pos)
            {
                string k=Kind(proto.prefabDesc);
                int n;
                nearby.TryGetValue(k,out n);
                nearby[k]=++n;
                if(k!="belt" && k!="sorter" && (n==10 || n==100)) v.Post(n==10 ? "player.ten" : "player.hundred",proto.ID);
                if(k=="belt" && Hits(belts,12)>=24) { belts.Clear(); v.Post("player.belts"); }
                Vector3 delta=pos-lastPlace;
                if(k!="belt" && k!="sorter" && proto.ID==lastProto && delta.sqrMagnitude>1 &&
                    delta.sqrMagnitude<400 && (delta-lastDelta).sqrMagnitude<1) rowLength++;
                else rowLength=0;
                if(rowLength==4) v.Post("player.row",proto.ID);
                lastProto=proto.ID; lastDelta=delta; lastPlace=pos;
                if(n==1) v.Post("player.new",proto.ID);
                if(k=="power" && powerState>0 && proto.prefabDesc.isPowerGen)
                    v.Post("player.generator",proto.ID,valid:()=>powerState>0);
                if(waiting>0 && k=="storage") v.Post("player.box",proto.ID);
                if(placed.ContainsKey(k) && t-placed[k]<12) v.Post("coop.same",proto.ID);
            }
            private void Upgrade(int id,int oldId,int newId)
            {
                try
                {
                    if(Paused || AutomationActor.IsCompanion || !Around || local==null || local.entityPool==null ||
                        id<=0 || id>=local.entityPool.Length || body==null || oldId==newId ||
                        !FactoryStock.Foreign(local,id) || (local.entityPool[id].pos-body.position).sqrMagnitude>900) return;
                    v.Post("player.upgrade",newId,delay:2,sum:true);
                }
                catch(Exception ex) { Fail(ex); }
            }
            private float mining=-1,queueing=-1,hover=-1,watching=-1,still=-1,packed=-1;
            private float night=-1,blocked=-1,detour=-1,boxes=-1,waitingLong=-1,study=-1,blackout=-1,storm=-1;
            private float bagCheck;
            private bool full,stood,starved,saidStopped;
            private void Scenes(bool moved)
            {
                var c=human.controller;
                bool digs=Around && c!=null && c.actionMine!=null && c.actionMine.miningId>0;
                Timed(ref mining,digs,6,"player.mine",()=>Around && c!=null && c.actionMine!=null && c.actionMine.miningId>0);
                var forge=human.mecha==null ? null : human.mecha.forge;
                Timed(ref queueing,Around && forge!=null && forge.tasks!=null && forge.tasks.Count>=5,8,
                    "player.forge",()=>Around && forge!=null && forge.tasks!=null && forge.tasks.Count>=5);
                Timed(ref hover,distance<16 && human.movementState==EMovementState.Fly && !moved,6,
                    "player.hover",()=>distance<16 && human.movementState==EMovementState.Fly);
                Timed(ref watching,distance<12 && !moved && kind=="build",8,"player.watch",()=>distance<12 && kind=="build");
                Timed(ref still,Around && !moved && !digs && human.isAlive,180,"player.still",()=>stood);
                if(stood && moved && Around) v.Post("player.moves");
                stood=float.IsPositiveInfinity(still);
                if(Around && t>=bagCheck)
                {
                    bagCheck=t+4;
                    full=human.package!=null && human.package.grids!=null && human.package.size<=human.package.grids.Length && human.package.isFull;
                }
                Timed(ref packed,Around && full,5,"player.full",()=>Around && full);
                Timed(ref night,Around && Sun<-.2f && Npc.Running,120,"sky.night",()=>Sun<0 && Npc.Running);
                Timed(ref blocked,kind=="siteblocked" || kind=="sitewait",40,"work.room",()=>kind=="siteblocked" || kind=="sitewait");
                Timed(ref detour,kind=="detour",15,"work.detour",()=>kind=="detour");
                Timed(ref boxes,kind=="waitbox",30,"work.box",()=>kind=="waitbox");
                Timed(ref blackout,power>=0 && power<50,90,"power.long",()=>power>=0 && power<50);
                Timed(ref storm,attack,90,"enemy.long",()=>attack);
                Recall();
            }
            private void Meetings()
            {
                bool moved=(human.position-humanPos).sqrMagnitude>.0025f;
                walking=body!=null && body.movementState==EMovementState.Walk && (body.position-npcPos).sqrMagnitude>.0025f;
                humanPos=human.position;
                if(body!=null) npcPos=body.position;
                if(distance>40 && apart<0) apart=t;
                if(distance<12 && !near)
                {
                    int times=Hits(visits,300);
                    if(!initial && (times>=3 || apart>=0 && t-apart>=120))
                    {
                        bool busy=kind=="build" || Starts(kind,"carry");
                        v.Post(times>=3 ? "near.again" : t-apart>900 ? "near.long" : busy ? "near.busy" :
                            Sun<0 ? "near.night" : "near.short",name:Description,valid:()=>distance<12);
                        if(times>=3) visits.Clear();
                    }
                    apart=-1;
                }
                near=distance<12;
                if(Around)
                {
                    if(close<0) close=t;
                    if(t-close>=60) farReady=true;
                }
                else close=-1;
                if(flight!=null) farReady=false;
                if(farReady && distance>300)
                { farReady=false; v.Post("player.far",valid:()=>distance>300); }
                Timed(ref stay,distance<8 && !moved,60,"near.stay",()=>distance<8);
                Timed(ref together,distance<15 && walking && moved && human.movementState==EMovementState.Walk,
                    15,"walk.together",()=>distance<15 && walking);
                var control=human.controller;
                float j=control==null || control.actionWalk==null ? 0 : control.actionWalk.jumpedTime;
                if(Around && j<jump && j<.4f && Hits(jumps,4)>=3) { v.Post("player.jump"); jumps.Clear(); }
                jump=j;
                bool passing=distance<40 && walking && human.movementState==EMovementState.Fly && moved;
                if(passing && !flyby) v.Post("player.flyby");
                flyby=passing;
                if(initial || moved || !human.isAlive || control!=null && control.actionMine!=null && control.actionMine.miningId>0) active=t;
                bool idle=t-active>=360;
                if(idle!=idling) v.Post(idle ? "player.idle" : "player.back",valid:()=>idling==idle);
                idling=idle;
                Scenes(moved);
            }
            private void Timed(ref float since,bool yes,float seconds,string key,Func<bool> valid,string name=null)
            {
                if(!yes) { since=-1; return; }
                if(since<0) since=t;
                if(t-since<seconds) return;
                v.Post(key,name:name,valid:valid);
                since=float.PositiveInfinity;
            }

            private bool Combat { get { return game.gameDesc!=null && game.gameDesc.isCombatMode; } }
            private bool saidLow,saidOut,saidFuel,saidEmpty;
            private int powerState,fuelState,gridCursor=1,largest,candidate,weight=-1,power=-1;
            private float lowAt=-1;
            private bool attack,dead,hurt,energy;
            private static double Energy(Player p)
            {
                return p==null || p.mecha==null || p.mecha.coreEnergyCap<=0 ? 1 : p.mecha.coreEnergy/p.mecha.coreEnergyCap;
            }
            private long capacity;
            private int highest=-1;
            internal PlanetFactory Site { get { return local; } }
            internal int GridId { get { return local==factory ? largest : 0; } }
            private bool GeneratorHelp()
            {
                if(generator<=0 || largest!=shortGrid || t-generatorAt>30 || capacity<=priorCapacity ||
                    factory==null || factory.entityPool==null || generator>=factory.entityPool.Length) return false;
                var e=factory.entityPool[generator];
                var ps=factory.powerSystem;
                if(e.id!=generator || e.powerGenId<=0 || ps==null || ps.genPool==null || e.powerGenId>=ps.genPool.Length) return false;
                var g=ps.genPool[e.powerGenId];
                return g.id==e.powerGenId && g.entityId==generator && g.networkId==largest && g.capacityCurrentTick>0 &&
                    FactoryStock.Foreign(factory,generator);
            }
            private void Grid()
            {
                var ps=factory==null ? null : factory.powerSystem;
                power=-1;
                if(ps==null || ps.netPool==null) return;
                int end=Math.Min(ps.netCursor,ps.netPool.Length);
                if(gridCursor==1) { candidate=0; weight=-1; }
                for(int budget=64;gridCursor<end && budget>0;gridCursor++,budget--)
                {
                    var net=ps.netPool[gridCursor];
                    if(net==null || net.id!=gridCursor || net.consumers==null) continue;
                    int size=net.consumers.Count;
                    if(size>weight) { candidate=gridCursor; weight=size; }
                }
                if(gridCursor>=end) { largest=candidate; gridCursor=1; }
                if(largest<=0 || largest>=end) return;
                var main=ps.netPool[largest];
                if(main!=null && main.id==largest)
                {
                    power=(int)Math.Floor(Math.Min(100,main.consumerRatio*100+.00001));
                    capacity=main.energyCapacity;
                    long mw=capacity*60/1000000;
                    int mark=mw>=10000 ? 10000 : mw>=5000 ? 5000 : mw>=1000 ? 1000 : mw>=100 ? 100 : 0;
                    if(mark>highest)
                    {
                        if(highest>=0) v.Post("capacity.grid",count:mark,name:mark==100 ? "100MW" : mark/1000+"GW",place:planet.id);
                        highest=mark;
                    }
                }
            }
            private int baseCount=-1,baseCursor=1;
            private void Safety()
            {
                Grid();
                if(power<0 || power>=97) lowAt=-1;
                else if(lowAt<0) lowAt=t;
                int state=power<0 ? 0 : power<70 ? 2 : lowAt>=0 && t-lowAt>=5 ? 1 : 0;
                if(state>powerState)
                {
                    v.Post(state==2 ? "power.out" : "power.low",count:power,valid:()=>powerState==state);
                    powerState=state;
                }
                else if(powerState>0 && power>=97)
                {
                    if(powerState==2) Remember("recall.power",0);
                    powerState=0;
                    if(GeneratorHelp())
                    {
                        var f=factory;
                        v.Post("shared.power",factory.entityPool[generator].protoId,place:f.planetId,valid:()=>factory==f && power>=97);
                    }
                    else v.Post("power.back",valid:()=>power>=97);
                    generator=0;
                }
                if(body!=null && body.mecha!=null)
                {
                    double ratio=Energy(body);
                    int level=ratio<.03 ? 2 : ratio<.2 ? 1 : 0;
                    if(level>fuelState || level==0 && fuelState!=0)
                    {
                        fuelState=level;
                        v.Post(level==2 ? "fuel.out" : level==1 ? "fuel.low" : "fuel.ok",valid:()=>fuelState==level);
                    }
                }
                if(dead==human.isAlive)
                {
                    dead=!human.isAlive;
                    if(dead) v.Post("player.dead",valid:()=>dead);
                    else v.Post("player.respawn",valid:()=>!dead);
                }
                bool low=!dead && Energy(human)<.1;
                if(low && !energy) v.Post("player.energy",valid:()=>energy);
                energy=low;
                bool hp=Combat && !dead && human.mecha!=null && human.mecha.hp<human.mecha.hpMaxApplied*.3;
                if(hp && !hurt) v.Post("player.hp",valid:()=>hurt);
                hurt=hp;
                bool danger=false;
                if(!Combat || !OnSite || factory.enemySystem==null || factory.enemySystem.bases==null)
                { baseCount=-1; baseCursor=1; attack=false; return; }
                if(planet!=previousPlanet) { baseCount=-1; baseCursor=1; attack=false; }
                {
                    var bases=factory.enemySystem.bases;
                    int count=bases.count;
                    if(baseCount>count)
                    {
                        int place=planet.id;
                        v.Post("joint.base",count:baseCount-count,place:place,
                            name:baseCount-count==1 ? "하나" : (baseCount-count)+"개",valid:()=>OnSite && planet.id==place && Combat);
                    }
                    baseCount=count;
                    if(bases.buffer==null) return;
                    int end=Math.Min(bases.cursor,bases.buffer.Length);
                    for(int budget=20;baseCursor<end && budget>0;baseCursor++,budget--)
                    {
                        int i=baseCursor; var b=bases.buffer[i];
                        if(b!=null && b.id==i && b.forms!=null && b.forms.Length>=2 && b.forms[0]!=null && b.forms[1]!=null && b.hasAssaultingUnit) { danger=true; break; }
                    }
                }
                if(!danger && baseCursor<Math.Min(factory.enemySystem.bases.cursor,factory.enemySystem.bases.buffer.Length)) return;
                baseCursor=1;
                if(danger!=attack) v.Post(danger ? "enemy.attack" : "enemy.end",valid:()=>attack==danger);
                attack=danger;
            }

            private float walkAt=-1,craftAt=-1,sameAt,changeAt,waitAt;
            private int waiting,lastBuilt;
            private bool asked,askedFar,stuck,stalled,donePending;
            private string oldKind,oldStatus,making,lastRaw,plain;
            private bool productive;
            private long previousHash;
            private static bool Ready(StorageComponent bag)
            {
                return bag!=null && bag.grids!=null && bag.size>=0 && bag.size<=bag.grids.Length;
            }
            private bool Has(int item) { return Ready(human.package) && human.package.GetItemCount(item)>0; }
            private string Harvest()
            {
                var mineAction=body==null || body.controller==null ? null : body.controller.actionMine;
                if(mineAction==null || mineAction.miningId<=0 || factory==null) return material;
                int i=mineAction.miningId;
                if(mineAction.miningType==EObjectType.Vegetable && factory.vegePool!=null && i<factory.vegePool.Length)
                {
                    var plant=LDB.veges.Select(factory.vegePool[i].protoId);
                    if(plant!=null && plant.MiningItem!=null && plant.MiningItem.Length>0)
                        return CompanionActivity.ItemName(plant.MiningItem[0]);
                }
                if(mineAction.miningType==EObjectType.Vein && factory.veinPool!=null && i<factory.veinPool.Length)
                    return CompanionActivity.ItemName(factory.veinPool[i].productId);
                return material;
            }
            private void Work()
            {
                const string skipped=" 재고가 이미 충분해서 출장을 취소했습니다.";
                if(oldStatus!=Npc.Status && Npc.Status!=null && Npc.Status.EndsWith(skipped,StringComparison.Ordinal))
                {
                    string ore=Npc.Status.Substring(0,Npc.Status.Length-skipped.Length);
                    if(ore.Length>0 && ore.Length<25 && ore.IndexOf('\n')<0) v.Post("trip.skip",name:ore);
                }
                int need=v.Remaining(Npc)>0 ? Npc.WaitingItem : 0;
                if(need!=waiting) { waitingLong=-1; waiting=need; waitAt=t; asked=askedFar=false; }
                if(Npc.Escort!=null) { sameAt=changeAt=t; return; }
                if(need>0 && t-waitAt>=120 && !asked && Around && Has(need))
                {
                    asked=true;
                    v.Post("ask.item",need,v.Remaining(Npc),valid:()=>waiting==need && Around && Has(need));
                }
                if(need>0 && t-waitAt>=300 && !askedFar && (!Around || !Has(need)))
                {
                    askedFar=true;
                    v.Post("ask.item.far",need,v.Remaining(Npc),valid:()=>waiting==need && (!Around || !Has(need)));
                }
                if(need>0 && t-waitAt>=600 && waitingLong<0)
                {
                    waitingLong=t;
                    v.Post("work.wait",need,valid:()=>waiting==need && t-waitAt>=600);
                }
                productive=hash!=previousHash && kind=="research";
                previousHash=hash;
                making=CompanionActivity.Making(body);
                Timed(ref craftAt,making!=null,60,"work.craft",()=>making!=null,making);
                Timed(ref walkAt,walking,40,"work.walk",()=>walking);
                if(oldKind!=kind || !Npc.Running || lastBuilt!=built || productive)
                {
                    sameAt=t; stuck=false;
                    if(kind=="gather" || kind=="gatherfuel" || kind=="mine")
                        v.Post("work.gather",name:Harvest(),valid:()=>kind=="mine" || Starts(kind,"gather"));
                    if(kind=="refuel") v.Post("work.fuel",valid:()=>kind=="refuel");
                }
                if(initial || oldStatus!=Npc.Status || lastBuilt!=built || walking || !Npc.Running || productive)
                { changeAt=t; stalled=false; }
                if(!stuck && t-sameAt>=360)
                { stuck=true; v.Post("work.stuck",valid:()=>stuck); }
                if(!stalled && t-changeAt>=600)
                { stalled=true; v.Post("stalled",valid:()=>stalled); }
                oldStatus=Npc.Status; oldKind=kind; lastBuilt=built;
                if(built-reported>=20 && !donePending && v.Setting>=Amount.Normal)
                { donePending=true; v.Post("work.done",count:built-reported); }
                if(donePending && !v.queue.Exists(r=>r.Cue=="work.done")) donePending=false;
            }
            internal void Spoken(string key)
            {
                if(Starts(key,"calendar.") || key=="idle.xmas" || key=="idle.newyear") dated=true;
                if(key=="power.low") saidLow=true;
                if(key=="power.out") saidOut=true;
                if(key=="power.back" || key=="shared.power") saidLow=saidOut=false;
                if(key=="fuel.low") saidFuel=true;
                if(key=="fuel.out") saidEmpty=true;
                if(key=="fuel.ok") saidFuel=saidEmpty=false;
                if((Starts(key,"hint.") || key=="work.stopped") && !v.answering)
                {
                    if(markHint!=null) markHint();
                    markHint=null; hintAfter=t+180;
                }
                if(key=="work.stopped") starved=saidStopped=true;
                if(key=="work.done") { reported=built; donePending=false; }
            }
            internal bool Valid(Request r)
            {
                if(Npc.Escort!=null && r.Topic==null && (Starts(r.Cue,"work") || Starts(r.Cue,"idle") ||
                    Starts(r.Cue,"ask.") || r.Cue=="stalled" || r.Cue=="near.busy" || r.Cue=="escort.end")) return false;
                if(r.Topic=="command" && (r.Cue=="say.come" && Npc.Escort!="come" ||
                    r.Cue=="say.follow" && Npc.Escort!="follow" || r.Cue=="say.work" && Npc.Escort!=null)) return false;
                if(r.Topic=="joke") return true;
                if(r.Topic=="go" && !Npc.Running || r.Topic=="rest" && Npc.Running) return false;
                if((Starts(r.Cue,"hint.") || r.Cue=="work.stopped") && (!OnSite || Building || t<hintAfter)) return false;
                if(!Npc.Running && r.Topic==null && (r.Cue=="error" || r.Cue=="player.watch" || r.Cue=="walk.together" ||
                    Starts(r.Cue,"hand.") || Starts(r.Cue,"fly.") || Starts(r.Cue,"player.leaves") ||
                    r.Cue=="solar.site" || r.Cue=="ships.fetch" || r.Cue=="mine.fuel" || r.Cue=="mine.refuel" || r.Cue=="fireice.use" || r.Cue=="skip.row" ||
                    r.Cue=="coop.extend" || r.Cue=="coop.tail" || r.Cue=="coop.use" || r.Cue=="home.resumed" ||
                    Starts(r.Cue,"work") || Starts(r.Cue,"ask.") || Starts(r.Cue,"fuel.") || Starts(r.Cue,"near.") ||
                    Starts(r.Cue,"stuck.") || Starts(r.Cue,"belt.long.") || r.Cue=="ground.given" ||
                    Starts(r.Cue,"bench.") || Starts(r.Cue,"idle") && r.Cue!="idle.rest" && r.Cue!="idle.complete" ||
                    Starts(r.Cue,"order.") && !Starts(r.Cue,"order.done.") && r.Cue!="order.pause" ||
                    Starts(r.Cue,"repair.") || Starts(r.Cue,"launch.") || r.Cue=="stalled")) return false;
                if(Starts(r.Cue,"player.removes.") && r.Place>0 && (local==null || r.Place!=local.planetId)) return false;
                if((Npc.Trip!=null || Npc.Following) && (!r.Radio && !Starts(r.Cue,"work.") || Starts(r.Cue,"meet."))) return false;
                switch(r.Cue)
                {
                    case "power.out": return !saidOut && power>=0 && power<70;
                    case "power.low": return !saidLow && !saidOut && power>=70 && power<97;
                    case "fuel.out": return !saidEmpty && Energy(body)<.03;
                    case "fuel.low": return !saidFuel && !saidEmpty && Energy(body)<.2;
                    case "near.night": return Sun<0;
                    case "near.busy": return kind=="build" || Starts(kind,"carry");
                    case "order.pause": return !Npc.Running && !Npc.Finished;
                    case "order.resume": return Npc.Running;
                    case "idle.factory": return factory!=null && factory.entityCount>0;
                    case "idle.complete": return Npc.Finished;
                    case "idle.rest": return !Npc.Running && !Npc.Finished;
                    case "idle.close": return distance<5;
                    case "idle.walk": return walking;
                    case "idle.wait": return waiting==r.Item;
                    case "idle.power": return power>=0;
                    case "idle.day": return Sun>=0;
                    case "idle.night": return Sun<0;
                    case "idle.sphere": return sphere>5;
                    case "player.warp": return human.warping;
                    case "player.star": return game.localStar!=null && planet!=null && planet.star!=game.localStar && game.localStar.displayName==r.V.Star;
                    case "tech.changed": return tech!=0;
                }
                return !Starts(r.Cue,"idle") || t-v.last>=(v.Setting==Amount.Much ? 60 : 150);
            }
            internal void Refresh(Request r)
            {
                if(r.Cue=="session.tally")
                {
                    int mine;
                    if(int.TryParse(r.V.What,out mine))
                    {
                        r.V.M=mine;
                        r.V.What=((long)mine+r.V.N.GetValueOrDefault()).ToString();
                        r.V.Item=r.V.N>mine ? "네가" : null;
                    }
                }
                if(r.Cue=="joint.fuel") r.V.N=(int)Math.Floor(100*Energy(human));
                if(r.Cue=="trip.skip") r.V.Item=r.V.What;
                if(Starts(r.Cue,"ask.item")) r.V.N=v.Remaining(Npc);
                if(r.Cue=="work.done") r.V.N=built-reported;
                if(r.Cue=="power.out" || r.Cue=="power.low" || r.Cue=="idle.power") r.V.N=power;
                if(r.Cue=="idle.factory" && factory!=null) r.V.N=factory.entityCount;
                if(r.Cue=="work.craft") r.V.Item=making;
                if(r.Cue=="work.gather") r.V.Item=Harvest();
                if(r.Cue=="near.busy") r.V.What=material ?? (kind=="build" ? "설비" : "짐");
            }

            private int tech,missingCube;
            private readonly int[] holders=new int[6],scanning=new int[6];
            private long hash;
            private float researchAt;
            private bool empty,warned;
            // Inspect only the inputs of labs already in this slice. An empty
            // lab may have cubes waiting on the sorter, belt or in its box.
            private int feedMask,scanFeeds;
            private void LabInputs(int entity)
            {
                var arms=factory.factorySystem.inserterPool;
                var entities=factory.entityPool;
                if(arms==null || entity<=0 || entity>=entities.Length || entities[entity].id!=entity ||
                    factory.entityConnPool==null || entity*16+16>factory.entityConnPool.Length) return;
                for(int i=0;i<16;i++)
                {
                    int other,slot; bool output;
                    factory.ReadObjectConn(entity,i,out output,out other,out slot);
                    if(other<=0 || other>=entities.Length || entities[other].id!=other) continue;
                    int a=entities[other].inserterId;
                    if(a<=0 || a>=arms.Length) continue;
                    var arm=arms[a];
                    if(arm.id!=a || arm.entityId!=other || arm.insertTarget!=entity) continue;
                    if(arm.itemCount>0 && arm.itemId>=6001 && arm.itemId<=6006) scanFeeds|=1<<(arm.itemId-6001);
                    int src=arm.pickTarget;
                    if(src<=0 || src>=entities.Length || entities[src].id!=src) continue;
                    int box=entities[src].storageId,belt=entities[src].beltId;
                    var boxes=factory.factoryStorage==null ? null : factory.factoryStorage.storagePool;
                    if(box>0 && boxes!=null && box<boxes.Length && boxes[box]!=null && boxes[box].entityId==src)
                        for(int k=0;k<6;k++)
                            if((arm.filter==0 || arm.filter==6001+k) && boxes[box].GetItemCount(6001+k)>0) scanFeeds|=1<<k;
                    var tr=factory.cargoTraffic;
                    if(belt<=0 || tr==null || tr.beltPool==null || belt>=tr.beltPool.Length || tr.beltPool[belt].id!=belt) continue;
                    int path=tr.beltPool[belt].segPathId;
                    if(path<=0 || tr.pathPool==null || path>=tr.pathPool.Length || path>=tr.pathCursor) continue;
                    var lane=tr.GetCargoPath(path);
                    int item=lane==null ? 0 : lane.GetItemIdAtRear();
                    if(item>=6001 && item<=6006 && (arm.filter==0 || arm.filter==item)) scanFeeds|=1<<(item-6001);
                }
            }
            private long CubeStock(int id)
            {
                var stats=game.statistics==null ? null : game.statistics.production;
                var pool=stats==null ? null : stats.factoryStatPool;
                if(pool==null || factory==null || factory.index<0 || factory.index>=pool.Length) return 0;
                var f=pool[factory.index];
                if(f==null || f.productIndices==null || id>=f.productIndices.Length || f.productPool==null) return 0;
                int k=f.productIndices[id];
                if(k<=0 || k>=f.productPool.Length || f.productPool[k]==null) return 0;
                var product=f.productPool[k];
                return (long)product.storageCount+product.importStorageCount+product.exportStorageCount;
            }
            private int MissingCube()
            {
                var p=tech<=0 || LDB.techs==null ? null : LDB.techs.Select(tech);
                if(p==null || p.Items==null || missingMask==0) return 0;
                int best=0,held=int.MaxValue;
                long stock=long.MaxValue;
                bool supplied=false;
                var lab=human.mecha==null ? null : human.mecha.lab;
                foreach(int id in p.Items)
                {
                    if(id<6001 || id>6006) continue;
                    int k=id-6001;
                    long n=CubeStock(id);
                    if((feedMask & (1<<k))!=0 || human.inhandItemId==id && human.inhandItemCount>0 || Has(id) || lab!=null && lab.itemPoints!=null && lab.itemPoints.GetCount(id)>0)
                    { supplied=true; continue; }
                    if(holders[k]>0 || n>0) supplied=true;
                    if((missingMask & (1<<k))==0 || holders[k]>held || holders[k]==held && n>=stock) continue;
                    best=id; held=holders[k]; stock=n;
                }
                return supplied ? best : 0;
            }
            private void Research()
            {
                var h=game.history;
                if(h==null || h.techStates==null || h.techQueue==null) return;
                int id=h.currentTech;
                TechState state;
                long value=id>0 && h.techStates.TryGetValue(id,out state) ? state.hashUploaded : 0;
                if(initial || tech!=id || value!=hash)
                {
                    researchAt=t; empty=warned=false; missingCube=0;
                }
                if(tech!=id) { study=-1; scan=1; missingMask=scanMask=0; }
                Timed(ref study,id>0,600,"tech.long",()=>tech==id);
                tech=id; hash=value;
                if(h.techQueueLength!=0) empty=false;
                if(t-researchAt<60) return;
                if(id==0 && h.techQueueLength==0 && !empty)
                { empty=true; v.Post("tech.empty",valid:()=>empty && tech==0); }
                if(id>0 && !warned)
                {
                    missingCube=MissingCube();
                    if(missingCube!=0) { warned=true; v.Post("tech.wait",missingCube,valid:()=>tech==id && warned && MissingCube()==missingCube); }
                }
            }
            // Count configured, stopped assemblers and labs in fixed-size slices.
            private int scan=1,badCount,badItem,missingMask,scanMask;
            private float scanAt;
            private readonly Dictionary<int,List<Fault>> newStops=new Dictionary<int,List<Fault>>();
            private bool StillStopped(Fault f)
            {
                Fault same;
                if(!faults.TryGetValue(f.Id,out same) || same!=f || f.Told || !Exists(f.Id) ||
                    local.entityPool[f.Id].protoId!=f.Proto || !FactoryStock.Foreign(local,f.Id)) return false;
                AssemblerComponent a;
                if(Machine(f.Id,out a)) return a.recipeId>0 && !a.replicating;
                var labs=local.factorySystem==null ? null : local.factorySystem.labPool;
                int k=local.entityPool[f.Id].labId;
                return labs!=null && k>0 && k<labs.Length && labs[k].id==k && labs[k].entityId==f.Id &&
                    !labs[k].replicating && (labs[k].researchMode ? labs[k].techId : labs[k].recipeId)>0;
            }
            private readonly Dictionary<int,int> stopped=new Dictionary<int,int>();
            // Only a confirmed new build can prompt a hint. Old equipment can answer a question.
            private bool OnSite
            {
                get { return local!=null && local==factory && game.localPlanet==planet && planet!=null && planet.loaded && planet.factoryLoaded &&
                    body!=null && body.planetData==planet && !Npc.Offscreen && !Npc.Following &&
                    Npc.Trip==null && !body.sailing && local.entityPool!=null; }
            }
            private bool Building
            {
                get { return human.controller==null || human.controller.actionBuild==null ||
                    human.controller.actionBuild.active || t-activeBuild<4; }
            }
            private sealed class Fault
            {
                internal int Id,Proto;
                internal long Built,Since;
                internal string Cue;
                internal bool Told;
            }
            private Dictionary<int,Fault> faults=new Dictionary<int,Fault>();
            private readonly Dictionary<string,List<Fault>> found=new Dictionary<string,List<Fault>>();
            private readonly Dictionary<int,int> shelves=new Dictionary<int,int>(),spare=new Dictionary<int,int>();
            private static readonly string[] advice={"hint.grid","hint.fuel","hint.hydrogen","hint.ammo",
                "hint.recipe","hint.station","hint.box"};
            private int survey=1,watchRecipe,oldRecipe,humanBuilt,duplicateItem,duplicateRecipe;
            private Fault duplicate;
            private long recipeAt;
            private float activeBuild=-10,hintAfter;
            private Action markHint;
            private bool Exists(int id)
            {
                return OnSite && id>0 && id<local.entityPool.Length && local.entityPool[id].id==id;
            }
            private StorageComponent Box(int id)
            {
                if(!Exists(id) || local.factoryStorage==null) return null;
                int k=local.entityPool[id].storageId;
                var pool=local.factoryStorage.storagePool;
                var box=k<=0 || pool==null || k>=pool.Length ? null : pool[k];
                return Ready(box) && box.id==k && box.entityId==id && box.size>0 && box.size<=120 ? box : null;
            }
            private string BoxItem(int id)
            {
                var box=Box(id);
                return box==null ? null : CompanionActivity.ItemName(box.grids[0].itemId);
            }
            private bool FedBox(int id)
            {
                if(local.entityConnPool==null || id*16+16>local.entityConnPool.Length) return false;
                for(int i=0;i<16;i++)
                {
                    int other,slot; bool output;
                    local.ReadObjectConn(id,i,out output,out other,out slot);
                    if(!output && Exists(other) && local.entityPool[other].inserterId>0) return true;
                }
                return false;
            }
            private bool Machine(int id,out AssemblerComponent a)
            {
                a=default(AssemblerComponent);
                if(!Exists(id) || local.factorySystem==null) return false;
                var arr=local.factorySystem.assemblerPool;
                int k=local.entityPool[id].assemblerId;
                if(arr==null || k<=0 || k>=arr.Length) return false;
                a=arr[k];
                return a.id==k && a.entityId==id;
            }
            private string Problem(int id)
            {
                if(!Exists(id) || !FactoryStock.Foreign(local,id)) return null;
                var e=local.entityPool[id];
                var ps=local.powerSystem;
                int c=e.powerConId,g=e.powerGenId;
                if(ps!=null && c>0 && ps.consumerPool!=null && c<ps.consumerPool.Length &&
                    ps.consumerPool[c].id==c && ps.consumerPool[c].entityId==id && ps.consumerPool[c].networkId==0) return "hint.grid";
                if(ps!=null && g>0 && ps.genPool!=null && g<ps.genPool.Length && largest>0)
                {
                    var gen=ps.genPool[g];
                    if(gen.id==g && gen.entityId==id && gen.networkId==largest && gen.fuelMask>0 && gen.fuelEnergy<=0 &&
                        gen.fuelCount==0) return "hint.fuel";
                }
                AssemblerComponent a;
                if(Machine(id,out a))
                {
                    if(a.recipeId==0) return "hint.recipe";
                    var data=a.recipeExecuteData;
                    if(a.recipeType==ERecipeType.Refine && !a.replicating && data!=null && data.products!=null &&
                        data.products.Length==2 && data.productCounts!=null && data.productCounts.Length==2 &&
                        a.produced!=null && a.produced.Length==2 && Array.IndexOf(data.products,1114)>=0)
                    {
                        int i=Array.IndexOf(data.products,1120);
                        if(i>=0 && a.produced[i]>19*data.productCounts[i]) return "hint.hydrogen";
                    }
                }
                if(e.stationId>0 && (e.protoId==2103 || e.protoId==2104) && local.transport!=null)
                {
                    var pool=local.transport.stationPool;
                    var hub=pool==null || e.stationId>=pool.Length ? null : pool[e.stationId];
                    if(hub!=null && hub.id==e.stationId && hub.entityId==id && hub.energy>0 &&
                        hub.idleDroneCount+hub.workDroneCount+hub.idleShipCount+hub.workShipCount==0 &&
                        ps!=null && ps.consumerPool!=null && ps.netPool!=null && c>0 && c<ps.consumerPool.Length &&
                        ps.consumerPool[c].networkId<ps.netPool.Length && FactorySurvey.NetworkFraction(ps,c,id)>0) return "hint.station";
                }
                if(e.storageId>0)
                {
                    var box=Box(id);
                    if(box!=null && box.isFull && FedBox(id)) return "hint.box";
                }
                if(Combat && e.turretId>0 && local.defenseSystem!=null && local.defenseSystem.turrets!=null)
                {
                    var pool=local.defenseSystem.turrets.buffer;
                    if(pool!=null && e.turretId<pool.Length)
                    {
                        var gun=pool[e.turretId];
                        if(gun.id==e.turretId && gun.type!=ETurretType.Laser && gun.itemCount<=0 && gun.bulletCount<=0)
                            return "hint.ammo";
                    }
                }
                return null;
            }
            private bool Current(Fault f,string cue)
            {
                Fault same;
                return faults.TryGetValue(f.Id,out same) && same==f && f.Cue==cue && Exists(f.Id) &&
                    local.entityPool[f.Id].protoId==f.Proto && Problem(f.Id)==cue;
            }
            private bool CanHint
            {
                get { return v.Setting!=Amount.Off && OnSite && !Building && t>=hintAfter && !v.queue.Exists(x=>Starts(x.Cue,"hint.") || x.Cue=="work.stopped"); }
            }
            internal void FillTest(Request request)
            {
                if(request.Item<=0 && (Starts(request.Cue,"ask.") || request.Cue=="say.help.item" ||
                    request.Cue=="say.need.item" || request.Cue=="say.again.need" || request.Cue=="idle.wait" ||
                    request.Cue=="work.wait" || request.Cue=="give.far")) request.Item=waiting;
                if(request.Cue=="say.what") request.V.What=Description;
                if(request.Cue=="say.where" && !float.IsInfinity(distance)) request.V.M=(int)Math.Round(distance);
                if(request.Cue=="say.help.power" && power>=0) request.V.N=power;
                if(request.Cue=="say.cannot.come") request.V.What=Npc.CannotWalk();
                if(Starts(request.Cue,"tech") && LDB.techs!=null)
                {
                    var study=LDB.techs.Select(request.Item>0 ? request.Item : tech);
                    if(study!=null) request.V.Tech=study.name;
                }
                if(Starts(request.Cue,"hint.")) AdviceFor(request,request.Cue);
            }
            private bool Advice(Request answer)
            {
                return AdviceFor(answer,null);
            }
            private bool AdviceFor(Request answer,string only)
            {
                if(!OnSite) return false;
                foreach(string cue in advice)
                {
                    if(only!=null && only!=cue) continue;
                    List<Fault> list;
                    if(!found.TryGetValue(cue,out list)) continue;
                    int need=cue=="hint.fuel" || cue=="hint.hydrogen" ? 3 : 1;
                    int n=0;
                    Fault[] group=null;
                    long tick=GameMain.gameTick;
                    for(int i=list.Count-1;i>=0;i--)
                    {
                        Fault f=list[i];
                        if(!Current(f,cue)) { f.Cue=null; list.RemoveAt(i); continue; }
                        if(answer==null && (f.Told || f.Built<=0 || tick-f.Built<3600 ||
                            tick-f.Since<(cue=="hint.box" || cue=="hint.station" ? 7200 : cue=="hint.ammo" ? 1800 : 0))) continue;
                        if(group==null) group=new Fault[need];
                        group[n++]=f;
                        if(n<need) continue;
                        string content=cue=="hint.box" ? BoxItem(f.Id) : null;
                        int[] ids=Array.ConvertAll(group,x=>x.Id);
                        Func<int,bool> valid=id=>{
                            foreach(var part in group) if(part.Id==id) return Current(part,cue);
                            return false;
                        };
                        if(answer!=null)
                        { answer.Targets=ids; answer.ValidTarget=valid; answer.Cue=cue; answer.Item=f.Proto; answer.V.N=n; answer.V.What=content; return true; }
                        markHint=()=>{ foreach(var part in group) part.Told=true; };
                        v.Post(cue,f.Proto,n,content,valid:()=>!Building && Array.TrueForAll(group,x=>Current(x,cue)) &&
                            (cue!="hint.box" || content==BoxItem(f.Id)));
                        var request=v.queue.FindLast(x=>x.Cue==cue && x.Item==f.Proto);
                        if(request!=null) { request.Targets=ids; request.ValidTarget=valid; }
                        return true;
                    }
                }
                return false;
            }
            private int Surplus(int id)
            {
                AssemblerComponent a;
                if(!Machine(id,out a) || !a.replicating || FactoryStock.Generation(local,id)<=0) return 0;
                var data=a.recipeExecuteData;
                if(data==null || data.products==null || data.products.Length!=1 || data.productCounts==null ||
                    data.productCounts.Length!=1 || a.produced==null || a.produced.Length!=1 ||
                    a.produced[0]<data.productCounts[0]*3) return 0;
                return data.products[0];
            }
            private void InspectRecipe()
            {
                int id=Window();
                AssemblerComponent a;
                if(!Machine(id,out a) || !FactoryStock.Foreign(local,id)) { watchRecipe=0; return; }
                if(id==watchRecipe && oldRecipe!=a.recipeId && a.recipeId>0 && a.recipeExecuteData!=null &&
                    a.recipeExecuteData.products!=null && a.recipeExecuteData.products.Length==1)
                {
                    Fault f;
                    if(faults.TryGetValue(id,out f) && f.Built>0 && !f.Told)
                    {
                        duplicate=f; recipeAt=GameMain.gameTick; duplicateRecipe=a.recipeId; duplicateItem=a.recipeExecuteData.products[0];
                    }
                }
                watchRecipe=id; oldRecipe=a.recipeId;
            }
            private bool SameProduct(Fault f,int recipe,int item)
            {
                AssemblerComponent a;
                Fault same; int other;
                return faults.TryGetValue(f.Id,out same) && same==f && Machine(f.Id,out a) &&
                    FactoryStock.Foreign(local,f.Id) && a.recipeId==recipe && spare.TryGetValue(item,out other) &&
                    other!=f.Id && Surplus(other)==item;
            }
            private bool DuplicateHint()
            {
                if(duplicate==null) return false;
                var f=duplicate;
                long age=GameMain.gameTick-f.Built;
                if(f.Told || GameMain.gameTick-recipeAt>21600) { duplicate=null; return false; }
                int recipe=duplicateRecipe,item=duplicateItem;
                if(age<3600 || !SameProduct(f,recipe,item)) return false;
                markHint=()=>f.Told=true;
                v.Post("hint.duplicate",item,valid:()=>SameProduct(f,recipe,item));
                return true;
            }
            [HarmonyLib.HarmonyPatch(typeof(MechaForge),"AddTask")]
            private static class Craft
            {
                private static void Postfix(MechaForge __instance,ForgeTask __result,int recipeId,int count)
                {
                    try
                    {
                        var w=listener;
                        if(__result==null || w==null || !w.OnSite || w.human.mecha==null ||
                            w.human.mecha.forge!=__instance || count<=0 || LDB.recipes==null) return;
                        var recipe=LDB.recipes.Select(recipeId);
                        if(recipe==null || recipe.Results==null || recipe.Results.Length!=1 ||
                            recipe.ResultCounts==null || recipe.ResultCounts.Length!=1) return;
                        int item=recipe.Results[0],id;
                        if(!w.shelves.TryGetValue(item,out id)) return;
                        var box=w.Box(id);
                        int n=box==null ? 0 : box.GetItemCount(item);
                        if(n>0 && n>=(long)count*recipe.ResultCounts[0] && w.CanHint)
                        {
                            w.markHint=null;
                            w.v.Post("hint.craft",item,n,valid:()=>!w.Building && w.Box(id)==box && box.GetItemCount(item)>=n);
                        }
                    }
                    catch(Exception ex) { Fail(ex); }
                }
            }
            private void Survey()
            {
                if(!OnSite || GameMain.isPaused) return;
                InspectRecipe();
                long tick=GameMain.gameTick;
                int end=Math.Min(local.entityCursor,local.entityPool.Length);
                for(int i=0;i<64 && survey<end;i++,survey++)
                {
                    int id=survey;
                    var e=local.entityPool[id];
                    if(e.id!=id) continue;
                    if(e.storageId>0)
                    {
                        var box=Box(id);
                        if(box!=null) for(int j=0;j<box.size;j++)
                            if(box.grids[j].count>0) shelves[box.grids[j].itemId]=id;
                    }
                    if(e.assemblerId>0)
                    {
                        int item=Surplus(id);
                        if(item>0) { spare[item]=id; continue; }
                    }
                    if(e.powerConId<=0 && e.powerGenId<=0 && e.storageId<=0 && e.turretId<=0 && e.assemblerId<=0) continue;
                    string cue=Problem(id);
                    Fault f;
                    if(!faults.TryGetValue(id,out f))
                    {
                        if(cue==null) continue;
                        faults[id]=f=new Fault { Id=id,Proto=e.protoId };
                    }
                    if(f.Cue==cue) continue;
                    if(f.Cue!=null)
                    {
                        List<Fault> prior;
                        if(found.TryGetValue(f.Cue,out prior)) prior.Remove(f);
                    }
                    f.Cue=cue; f.Since=tick;
                    if(cue==null) continue;
                    List<Fault> list;
                    if(!found.TryGetValue(cue,out list)) found[cue]=list=new List<Fault>();
                    list.Remove(f);
                    if(list.Count==12)
                    {
                        int old=list.FindIndex(x=>x.Built==0 || x.Told);
                        if(old<0 && f.Built==0) continue;
                        list.RemoveAt(Math.Max(0,old));
                    }
                    list.Add(f);
                }
                if(survey>=end) survey=1;
                if(CanHint && tick>=adviceTick)
                {
                    adviceTick=tick+120;
                    if(!Advice(null) && !DuplicateHint()) GhostHint();
                }
                if(checkBatch!=null && tick>=batchTick && !Building)
                {
                    var b=checkBatch;
                    batchTick=tick+120;
                    if(b.Cancelled || tick>b.Until) checkBatch=null;
                    else if(RunningBatch(b))
                    {
                        checkBatch=null;
                        v.Post("joint.batch",count:b.Machines.Count);
                    }
                }
            }
            private long adviceTick,batchTick;
            private Batch checkBatch;
            private bool RunningBatch(Batch b)
            {
                if(b.Left!=0 || b.Machines.Count<2 || b.Machines.Count>64) return false;
                foreach(int id in b.Machines)
                {
                    if(!Exists(id) || !FactoryStock.Foreign(local,id)) return false;
                    AssemblerComponent a;
                    if(Machine(id,out a)) { if(!a.replicating) return false; }
                    else
                    {
                        int k=local.entityPool[id].labId;
                        var labs=local.factorySystem==null ? null : local.factorySystem.labPool;
                        if(labs==null || k<=0 || k>=labs.Length || labs[k].id!=k || labs[k].entityId!=id || !labs[k].replicating) return false;
                    }
                }
                return true;
            }
            private bool Unpaid(int id,int item)
            {
                if(!OnSite || local.prebuildPool==null || id<=0 || id>=local.prebuildPool.Length) return false;
                var g=local.prebuildPool[id];
                Batch b;
                return ghosts.TryGetValue(Key(local.planetId,id),out b) && b==wave &&
                    g.id==id && g.protoId==item && g.itemRequired>0 && !g.isDestroyed &&
                    (human.position-g.pos).sqrMagnitude<=6400 && !CompanionConstruction.Owned(local,id);
            }
            private void GhostHint()
            {
                var b=wave;
                if(b==null || b.Told || b.Left<10 || GameMain.gameTick-b.Created<3600 || !Ready(human.package)) return;
                foreach(var group in b.Pending)
                {
                    int item=group.Key;
                    if(group.Value.Count<10 || Has(item) || human.inhandItemId==item) continue;
                    var sites=group.Value.FindAll(id=>Unpaid(id,item));
                    if(sites.Count<10) continue;
                    markHint=()=>b.Told=true;
                    v.Post("hint.ghost",item,sites.Count,valid:()=>wave==b && !Building && !Has(item) &&
                        Ready(human.package) && human.inhandItemId!=item && sites.TrueForAll(id=>Unpaid(id,item)));
                    return;
                }
            }
            private void Machines()
            {
                var sys=factory==null ? null : factory.factorySystem;
                if(!OnSite || t<scanAt || sys==null || sys.assemblerPool==null || sys.labPool==null || factory.entityPool==null) return;
                if(scan==1) { stopped.Clear(); newStops.Clear(); scanMask=scanFeeds=0; Array.Clear(scanning,0,6); }
                int split=Math.Min(sys.assemblerCursor,sys.assemblerPool.Length);
                int end=split+Math.Min(sys.labCursor,sys.labPool.Length)-1;
                for(int i=0;i<64 && scan<end;i++,scan++)
                {
                    int entity;
                    if(scan<split)
                    {
                        var a=sys.assemblerPool[scan];
                        if(a.id!=scan || a.recipeId<=0 || a.replicating) continue;
                        entity=a.entityId;
                    }
                    else
                    {
                        int j=scan-split+1;
                        var l=sys.labPool[j];
                        if(l.id!=j || (l.researchMode ? l.techId : l.recipeId)<=0) continue;
                        entity=l.entityId;
                        if(l.researchMode && l.techId==tech && l.matrixServed!=null && LabComponent.matrixPoints!=null)
                        {
                            LabInputs(entity);
                            for(int k=0;k<6 && k<l.matrixServed.Length && k<LabComponent.matrixPoints.Length;k++)
                            {
                                if(l.matrixServed[k]>0) scanning[k]++;
                                if(!l.replicating && l.matrixServed[k]<LabComponent.matrixPoints[k]) scanMask|=1<<k;
                            }
                        }
                        if(l.replicating) continue;
                    }
                    if(entity<=0 || entity>=factory.entityPool.Length) continue;
                    int item=factory.entityPool[entity].protoId,n;
                    stopped.TryGetValue(item,out n);
                    stopped[item]=n+1;
                    Fault f;
                    if(faults.TryGetValue(entity,out f) && !f.Told && f.Built>0 && f.Proto==item &&
                        GameMain.gameTick-f.Built>=3600 && FactoryStock.Foreign(factory,entity))
                    {
                        List<Fault> group;
                        if(!newStops.TryGetValue(item,out group)) newStops[item]=group=new List<Fault>(10);
                        if(group.Count<10) group.Add(f);
                    }
                }
                if(scan<end) return;
                Array.Copy(scanning,holders,6);
                feedMask=scanFeeds; missingMask=scanMask; badCount=0;
                foreach(var pair in stopped)
                    if(pair.Value>badCount) { badCount=pair.Value; badItem=pair.Key; }
                List<Fault> fresh;
                if(badCount>=10 && !starved && newStops.TryGetValue(badItem,out fresh) && fresh.Count==10 &&
                    CanHint && fresh.TrueForAll(StillStopped))
                {
                    markHint=()=>{ foreach(var part in fresh) part.Told=true; };
                    v.Post("work.stopped",badItem,fresh.Count,valid:()=>OnSite && !Building && fresh.TrueForAll(StillStopped));
                }
                if(saidStopped && badCount==0) v.Post("work.clear",valid:()=>badCount==0 && OnSite);
                if(badCount==0) starved=saidStopped=false;
                scan=1; scanAt=t+30;
            }

            private static readonly int[] Hours={1,2,3,5,10,20,30,50,100},Counts={100,250,500,1000,2500,5000,10000,20000},
                Rates={100,500,1000,3000,10000},Percents={1,5,10,15,20,25,30,40,50,60,70,75,80,90,95,99,100},
                Products={1101,1104,6001,6002,6003,6004,6005,6006,5002,1501,1503};
            private int countMax,hours,sphere,sphereHigh,productCursor;
            private bool node;
            private StarData sphereStar;
            private float sphereAt;
            private readonly long[] totals=new long[Products.Length];
            private readonly int[] peak=new int[Products.Length];
            private readonly bool[] made=new bool[Products.Length],sampled=new bool[Products.Length];
            private readonly Dictionary<int,int> countHistory=new Dictionary<int,int>();
            private bool allColors;
            private readonly long[] colors=new long[6];
            // Ten non-overlapping minute samples, then two game minutes below half.
            private readonly long[,] rates=new long[Products.Length,10];
            private readonly long[] minuteAt=new long[Products.Length],dropAt=new long[Products.Length],
                rolling=new long[Products.Length];
            private readonly int[] windows=new int[Products.Length];
            private void CheckRate(int index,long minute)
            {
                long now=GameMain.gameTick;
                if(windows[index]>=10 && rolling[index]>0 && 20*minute<rolling[index])
                {
                    if(dropAt[index]==0) dropAt[index]=now;
                    else if(now-dropAt[index]>=7200)
                    {
                        v.Post("joint.drop",Products[index],(int)Math.Min(int.MaxValue,minute));
                        dropAt[index]=long.MaxValue;
                    }
                }
                else dropAt[index]=0;
                if(now-joined<3600 || now-minuteAt[index]<3600) return;
                int i=windows[index]++%10;
                rolling[index]+=minute-rates[index,i];
                rates[index,i]=minute; minuteAt[index]=now;
            }
            private void Product(int index)
            {
                var stats=game.statistics==null ? null : game.statistics.production;
                if(stats==null || stats.factoryStatPool==null) return;
                int id=Products[index];
                long total=0,minute=0;
                bool check=index==7 && !allColors;
                if(check) Array.Clear(colors,0,6);
                for(int j=0;j<game.factoryCount && j<stats.factoryStatPool.Length;j++)
                {
                    var f=stats.factoryStatPool[j];
                    if(f==null || f.productIndices==null || id>=f.productIndices.Length || f.productPool==null) continue;
                    if(check)
                        for(int c=0;c<6;c++)
                        {
                            int ix=f.productIndices[6001+c];
                            if(ix<=0 || ix>=f.productPool.Length || f.productPool[ix]==null) continue;
                            var data=f.productPool[ix].total;
                            if(data!=null && data.Length>0) colors[c]+=data[0];
                        }
                    int k=f.productIndices[id];
                    if(k<=0 || k>=f.productPool.Length) continue;
                    var product=f.productPool[k];
                    if(product==null || product.total==null || product.total.Length<7) continue;
                    total+=product.total[6]; minute+=product.total[0];
                }
                CheckRate(index,minute);
                if(check && Array.TrueForAll(colors,n=>n>=60))
                {
                    allColors=true;
                    if(sampled[index]) v.Post("capacity.cubes");
                }
                if(!made[index] && total>0)
                {
                    made[index]=true;
                    if(sampled[index] && index>=2)
                        v.Post(index<8 ? (v.rng.Next(6)==0 ? "cube" : "cube."+id) : index==8 ? "first.ship" : index==9 ? "first.sail" : "first.rocket",id);
                }
                if(sampled[index] && index<8 && total>totals[index])
                {
                    int mark=total>=10000 ? 10000 : total>=1000 ? 1000 : total>=100 ? 100 : 0;
                    if(mark>0 && totals[index]<mark) v.Post("made."+mark,id,mark);
                }
                totals[index]=Math.Max(totals[index],total);
                if(index<8 && minute>peak[index])
                {
                    if(sampled[index])
                        foreach(int n in Rates) if(peak[index]<n && minute>=n) v.Post("rate",id,n);
                    peak[index]=(int)Math.Min(int.MaxValue,minute);
                }
                sampled[index]=true;
            }
            private static int Pct(long a,long b) { return b<=0 ? 0 : (int)Math.Max(0,Math.Min(100,100.0*a/b)); }
            private int layoutProgress,layoutTarget;
            private int Layout()
            {
                if(layoutTarget!=Npc.Target) { layoutTarget=Npc.Target; layoutProgress=0; }
                string s=Npc.Status ?? "";
                const string prefix="건설 중 ";
                int at=s.LastIndexOf(prefix,StringComparison.Ordinal);
                if(at>=0)
                {
                    at+=prefix.Length;
                    int split=s.IndexOf(" / ",at,StringComparison.Ordinal);
                    int end=split<0 ? -1 : s.IndexOf('개',split);
                    int n,total;
                    if(split>at && end>split+3 && int.TryParse(s.Substring(at,split-at),out n) &&
                        int.TryParse(s.Substring(split+3,end-split-3),out total)) layoutProgress=Pct(n,total);
                }
                return layoutProgress;
            }
            private void Milestones()
            {
                int h=(int)(GameMain.gameTick/216000);
                if(!initial && h>hours) foreach(int n in Hours) if(hours<n && h>=n) v.Post(n==2 ? "hours" : "hours."+n,count:n);
                hours=h;
                if(factory!=null)
                {
                    int count=factory.entityCount;
                    if(planet!=previousPlanet && countHistory.ContainsKey(planet.id)) countMax=Math.Max(countMax,countHistory[planet.id]);
                    if(!initial && count>countMax)
                        foreach(int n in Counts) if(countMax<n && count>=n) v.Post(n==250 ? "count" : "count."+n,count:n,place:planet.id);
                    countMax=Math.Max(countMax,count);
                    countHistory[planet.id]=countMax;
                }
                if(initial) for(int i=0;i<Products.Length;i++) Product(i);
                else { Product(productCursor); productCursor=(productCursor+1)%Products.Length; }
                if(planet!=null && planet.star!=null && (t>=sphereAt || sphereStar!=planet.star))
                {
                    bool baseline=sphereStar!=planet.star;
                    sphereStar=planet.star;
                    sphereAt=t+5;
                    int i=sphereStar.index;
                    var s=game.dysonSpheres==null || i<0 || i>=game.dysonSpheres.Length ? null : game.dysonSpheres[i];
                    bool exists=s!=null && s.layersIdBased!=null;
                    bool any=exists && s.totalConstructedNodeCount>0;
                    sphere=exists ? Pct(s.totalConstructedCellPoint+s.totalConstructedStructurePoint,s.totalCellPoint+s.totalStructurePoint) : 0;
                    if(baseline) { node=any; sphereHigh=sphere; }
                    if(any && !node) { node=true; v.Post("sphere.node"); }
                    if(sphere>sphereHigh) foreach(int n in Percents) if(sphereHigh<n && sphere>=n) v.Post("sphere."+n,count:n);
                    sphereHigh=Math.Max(sphereHigh,sphere);
                }
                Steps=first.Contains("power") ? 1 : 0;
                for(int i=2;i<=6;i++) if(made[i]) Steps=i;
                if(node || made[10]) Steps=7;
                if(sphere==100) Steps=8;
                Progress=0;
                if(Npc.Finished) Progress=100;
                else if(Npc.SphereOrder) Progress=sphere;
                else if(Npc.Goal==CompanionGoal.Factory) Progress=Layout();
                else if(Npc.Goal==CompanionGoal.Supply && body!=null && body.package!=null)
                    Progress=Pct(body.package.GetItemCount(Npc.Target),Npc.Quantity);
                else if(Npc.Goal==CompanionGoal.Research && game.history!=null && game.history.techStates!=null)
                {
                    TechState state;
                    if(game.history.techStates.TryGetValue(Npc.Target,out state)) Progress=Pct(state.hashUploaded,state.hashNeeded);
                }
            }
            private float nextIdle,oldSun;
            private static string DateCue(DateTime date)
            {
                switch(date.Month*100+date.Day)
                {
                    case 101: return "idle.newyear";
                    case 1224: case 1225: return "idle.xmas";
                    case 1231: return "calendar.end";
                    case 214: return "calendar.chocolate";
                    case 401: return "calendar.april";
                    case 505: return "calendar.children";
                    case 1009: return "calendar.hangul";
                    case 1031: return "calendar.halloween";
                    case 1111: return "calendar.sticks";
                    default: return date.Day==1 ? "calendar.month" : null;
                }
            }
            private void Idle()
            {
                float sun=Sun,delta=sun-oldSun;
                if(!initial && Around && previousPlanet==planet && t>v.start)
                {
                    if(sun>=0 && oldSun<0) v.Post("sky.dawn",valid:()=>Sun>=0 && Sun<.25f);
                    if(sun<0 && oldSun>=0) v.Post("sky.dusk",valid:()=>Sun<0 && Sun>-.25f);
                }
                oldSun=sun;
                bool gas=human.planetData!=null && human.planetData.type==EPlanetType.Gas;
                if(v.Setting<Amount.Normal || !Around && !gas || t<nextIdle || t-Math.Max(v.start,v.last)<(v.Setting==Amount.Much ? 60 : 150)) return;
                nextIdle=t+5;
                if(gas && !Around)
                {
                    v.Post("idle.gas",valid:()=>human.planetData!=null && human.planetData.type==EPlanetType.Gas);
                    return;
                }
                var options=new List<string>{"idle","idle.joke",sun<0 ? "idle.night" : "idle.day"};
                if(Math.Abs(sun)<.12f && delta!=0) options.Add(delta>0 ? "idle.sunrise" : "idle.sunset");
                string theme=Theme(planet);
                if(theme!=null) options.Add("idle."+theme);
                var date=DateTime.Now;
                int h=date.Hour;
                if(h<=4) options.Add("idle.late");
                else if(h<=8) options.Add("idle.morning");
                if(h==12 || h==18 || h==19) options.Add("idle.meal");
                if(date.DayOfWeek==DayOfWeek.Saturday || date.DayOfWeek==DayOfWeek.Sunday) options.Add("idle.weekend");
                string occasion=dated ? null : DateCue(date);
                if(occasion!=null && Around && (!Npc.Running || Npc.Finished || kind=="idle" || kind=="next"))
                {
                    v.Post(occasion,valid:()=>!dated && Around && (!Npc.Running || Npc.Finished || kind=="idle" || kind=="next") &&
                        DateCue(DateTime.Now)==occasion &&
                        t-v.last>=(v.Setting==Amount.Much ? 60 : 150));
                    return;
                }
                if(factory!=null && factory.entityCount>0) options.Add("idle.factory");
                if(power>=0) options.Add("idle.power");
                if(sphere>5) options.Add("idle.sphere");
                if(waiting>0) options.Add("idle.wait");
                if(walking) options.Add("idle.walk");
                if(planet!=null && planet.windStrength>0) options.Add("idle.wind");
                if(t-v.start>7200) options.Add("idle.long");
                if(h==0) options.Add("idle.midnight");
                if(t-v.start>=14400) options.Add("idle.four");
                if(t-Math.Max(v.start,v.last)>600) options.Add("idle.quiet");
                if(planet!=null && planet.windStrength==0) options.Add("idle.calm");
                if(planet!=null && planet.windStrength>1.3f) options.Add("idle.gale");
                if(!Npc.Running && !Npc.Finished) options.Add("idle.rest");
                if(distance<5) options.Add("idle.close");
                if(Npc.Finished) options.Add("idle.complete");
                string key=options[v.rng.Next(options.Count)];
                v.Post(key,key=="idle.wait" ? waiting : 0,key=="idle.power" ? power : factory==null ? 0 : factory.entityCount);
            }
            private static string Duration(long ticks)
            {
                long minutes=Math.Max(0,ticks)/3600;
                return minutes==0 ? "1분 미만" : minutes<60 ? minutes+"분" : minutes/60+"시간 "+minutes%60+"분";
            }
            internal void Answer(Request r)
            {
                bool again=Starts(r.Cue,"say.again.");
                switch(r.Topic)
                {
                    case "time":
                        r.V.What=Duration(GameMain.gameTick);
                        r.V.Item=Duration(GameMain.gameTick-joined);
                        break;
                    case "help":
                        var history=game.history;
                        if(power>=0 && power<97) { r.Cue="say.help.power"; r.V.N=power; }
                        else if(waiting>0) { r.Cue="say.help.item"; r.Item=waiting; r.V.N=v.Remaining(Npc); }
                        else if(history!=null && history.techQueue!=null && history.currentTech==0 && history.techQueueLength==0)
                            r.Cue="say.help.queue";
                        else if(history!=null && history.currentTech==tech && tech>0 && (r.Item=MissingCube())>0)
                            r.Cue="say.help.cube";
                        else if(!Advice(r)) r.Cue="say.help.free";
                        break;
                    case "what": r.V.What=Npc.Escort=="follow" ? "널 따라가는 중" : Npc.Escort=="come" ?
                        Npc.NearPlayer ? "네 옆에서 대기 중" : "네가 있는 데로 가는 중" : Description; break;
                    case "need":
                        r.Cue=again && waiting>0 ? "say.again.need" : waiting>0 ? "say.need.item" : "say.need.none";
                        r.Item=waiting; r.V.N=v.Remaining(Npc); break;
                    case "where":
                        if(Npc.Following || flight!=null || planet==null || body!=null && body.sailing) r.Cue="say.where.space";
                        else if(float.IsInfinity(distance)) r.Cue="say.where.far";
                        else r.V.M=(int)Math.Round(distance);
                        break;
                    case "factory":
                        r.Cue=again && badCount>0 ? "say.again.factory" : badCount>0 ? "say.factory.bad" : "say.factory.ok";
                        r.Item=badCount>0 ? badItem : 0; r.V.N=badCount; break;
                    case "power":
                        r.Cue=again && power>=0 ? "say.again.power" : power<0 ? "say.power.none" : power<97 ? "say.power.low" : "say.power.ok";
                        r.V.N=power; break;
                    case "progress":
                        r.Cue=Npc.Finished ? "say.progress.done" : Npc.Goal==CompanionGoal.Automatic && !Npc.SphereOrder ? "say.progress.none" : again && Progress>0 ? "say.again.progress" : Progress==0 ? "say.progress.early" : "say.progress"; r.V.N=Progress; break;
                }
            }
        }
    }
}
