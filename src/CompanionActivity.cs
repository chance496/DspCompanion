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
            string wait=npc.RequestWait;
            if(wait!=null) return CompanionLines.StatusText(wait);
            if(npc.AlongPending) return CompanionLines.StatusText(npc.AlongStatus);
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
            name = CompanionLines.StatusText(name.Trim());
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
            item=CompanionLines.StatusText(item);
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
                return Short(name,line.Contains("리뱀핑 완료") ? " 공장 개선 완료" : " 공장 개선 중");
            }
            int at = line.LastIndexOf('\n');
            if (at >= 0) line = line.Substring(at + 1).Trim();
            if(status!=null && status.Contains("궤도 채집기용 축전지")) return line.Contains("회수") ? "궤도 수집기용 축전지 회수 중" :
                line.Contains("충전 중") ? "궤도 수집기용 축전지 충전 중" : "궤도 수집기용 축전지 준비 중";
            if(status!=null && status.Contains("궤도 채집기 자재")) return "궤도 수집기 재료 준비 중";
            if(status!=null && (status.StartsWith("작업대 설치 · ",StringComparison.Ordinal) || status.Contains("\n작업대 설치 · ")))
                return "제작용 조립기 설치 중";
            const string bench="작업대에서 ";
            if(line.StartsWith(bench,StringComparison.Ordinal))
            {
                bool preparing=line.Contains(" 만들 준비");
                int end=line.LastIndexOf(preparing ? " 만들 준비" : " 만드는 중",StringComparison.Ordinal);
                if(end>bench.Length) return Short("조립기에서 "+line.Substring(bench.Length,end-bench.Length),
                    preparing ? " 제작 준비 중" : " 제작 중");
            }
            if(line.Contains("작업대로 이동")) return "제작용 조립기로 이동 중";
            if(line.Contains("작업대 놓을 자리")) return "제작용 조립기 자리 찾는 중";
            if(RowReason(line)) return CompanionLines.StatusText(line);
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
            if (line.Contains("운반 중")) return line.Contains("큐브") || line.Contains("매트릭스") ? "큐브 운반 중" : "재료 운반 중";
            if (line.Contains("이동 중") || line.Contains("위치로 이동"))
                return line.Contains("수거") || line.Contains("보관함") ? "재료 수령 장소로 이동 중" :
                    line.Contains("부지") || line.Contains("건설") || line.Contains("설치") ? "건설 현장으로 이동 중" : "작업지로 이동 중";
            if (line.Contains("초 뒤 부지") || line.Contains("초 후 부지")) return "부지 재확인 대기";
            if (line.Contains("건설 위치가 막혀")) return "건설 위치 확인 중";
            if (line.Contains("전력 타워 위치 조정")) return "전력 설비 위치 조정 중";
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
            if (line.Contains("재고 수거") || line.Contains("수거 중") || line.Contains("일괄 수거")) return "재료 수거 중";
            if (line.Contains("재고") || line.Contains("건설 자재")) return "재료 확인 중";
            if (line.Contains("전력") || line.Contains("발전") || line.Contains("송전")) return "전력망 확인 중";
            if (line.Contains("연결 중")) return "공급 설비 연결 중";
            if (line.Contains("연결") || line.Contains("경로")) return "공급 경로 확인 중";
            if (line.Contains("큐브") || line.Contains("매트릭스")) return "연구 큐브 보급 중";
            if (line.Contains("연구") || status != null && status.Contains("기술 연구")) return "기술 연구 중";
            if (line.Contains("입고 대기") || line.Contains("공급 대기")) return "재료 입고 대기";
            if (line.Contains("생산") || line.Contains("공급")) return "생산 설비 확인 중";
            if (line.Contains("건설")) return "건설 준비 중";
            if (line.Length > 0 && line.Length <= 19 && line.EndsWith("중", StringComparison.Ordinal)) return CompanionLines.StatusText(line);
            return step ?? "작업 진행 중";
        }

        private static string ItemKind(string value,string kind,out string item)
        {
            int split=value.LastIndexOf(" · ",StringComparison.Ordinal);
            item=CompanionLines.StatusText((split<0 ? value : value.Substring(split+3)).Trim());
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
            if(line.StartsWith("Blocks ",StringComparison.Ordinal) &&
                (line.EndsWith(" parts",StringComparison.Ordinal) || line.EndsWith(" partwalk",StringComparison.Ordinal)))
            {
                item=CompanionLines.PartName(line);
                return line.EndsWith(" parts",StringComparison.Ordinal) ? "parts" : "partwalk";
            }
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
        internal struct Entry { internal PlanetaryFreight.Drain Drain; internal string Cue,What; internal int Item,Count,Place; internal long Tick; }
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
                    CompanionActivity.ItemName(e.Place) : null) ?? CompanionActivity.ItemName(e.Item) ?? "재료";
                string amount=e.Count>0 ? " "+e.Count.ToString("N0")+"개" : "";
                switch(e.Cue)
                {
                    case "coop.release": result.Add(item+" 벨트 끝 사용 종료"); break;
                    case "repair.wait": result.Add("플레이어 건설 중 · 수리 연기"); break;
                    case "coop.tail": result.Add(item+" 벨트 끝을 화물 정거장에 연결"); break;
                    case "coop.end": result.Add("플레이어 "+item+" 벨트 끝에 동료 공장 연결"); break;
                    case "coop.use": result.Add("플레이어 공장에서 "+item+amount+" 사용"); break;
                    case "skip.row": case "coop.skip": result.Add(item+" 공급 충분 · 건설 생략"); break;
                    case "coop.extend": result.Add(item+" 공급량 부족 추정"); break;
                    case "coop.fixed": result.Add(item+" 보충 · 재가동"); break;
                    case "coop.power": result.Add("발전 설비 수 증가"); break;
                    case "coop.link": result.Add("끊긴 전력망 연결"); break;
                    case "coop.jam": result.Add(item+" 적체 추정 · 추가 건설 보류"); break;
                    case "repair.left": result.Add(item+" 등 총"+amount+" 철거 못 함 · 그대로 둠"); break;
                    case "coop.station": result.Add("화물 정거장에서 "+item+" 공동 사용"); break;
                    case "take.player": result.Add("플레이어 쪽에서 "+item+amount+" 사용"); break;
                    case "put.box": result.Add("상자에 "+item+amount+" 보관"); break;
                    case "hand.over": result.Add("플레이어에게 "+item+amount+" 전달"); break;
                    case "repair.refused": result.Add(item+" 빼고 재가동"); break;
                    case "repair.start": result.Add(item+" 수리 시작"); break;
                    case "repair.done": result.Add(item+" 수리 완료"); break;
                    case "repair.given": result.Add("플레이어가 놓은 "+item+" 사용"); break;
                    case "repair.setup": result.Add(item+" 설정 완료"); break;
                    case "repair.yield": result.Add(item+" 자리 비워 둠"); break;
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
            Report(cue,item,count,place,what,null);
        }
        internal static void Report(string cue,int item,int count,int place,string what,PlanetaryFreight.Drain drain)
        {
            if(!Listening) return;
            try
            {
                lock(news)
                {
                    if(!Listening || string.IsNullOrEmpty(cue)) return;
                    news[(read+size)%64]=new Entry { Cue=cue,Item=item,Count=count,Place=place,What=what,Drain=drain,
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
> 목표부터 [goal] = 동료 창에서 내 목표를 고르면 돼.
> 일단 쉬어 [rest] = 그래. 잠깐 멈춰 있을게.
안녕. {me:이야}.
도착했어. 할 일은 동료 창에서 정해 주면 돼.
불러 줘서 왔어. 반갑다.
안녕. 둘이 하면 조금은 빨라지겠지.
안녕. 공장 지을 자리부터 눈에 들어오네.
나 왔어. 너는 하던 거 그대로 해.
안녕. 내가 지은 것도 편하게 써.
안녕. 어디서부터 같이 할까?
> 내 옆부터 [come] = 우선 네 옆으로 갈게.
> 일 정할게 [goal] = 동료 창에서 맡길 일을 고를 수 있어.
안녕. 이제 둘이서 일하겠네.
나 왔어. 인사부터 하고 보니 좀 어색하네.
반가워. 내 이름은 네가 붙여도 돼.
앞으로 나랑 같이 공장 짓겠네.
안녕. 공장 얘긴 천천히 해도 돼.
안녕. 난 말하는 것보다 공장 짓는 게 편해.
안녕. 같이 일하게 돼서 반가워.
처음부터 큰일을 맡길 필요는 없어.
#meet.load
다시 왔네. 뭐부터 볼래?
> 연구 [tech] = 연구 화면 열었어.
> 스피어 [sphere] = 스피어 화면 열었어.
> 네 가방 [trade] = 물건 교환 창을 열었어.
왔구나. 다시 만나네.
저장한 공장으로 돌아왔네.
저장한 데서 그대로 이어가면 돼.
왔구나. {me:이야}. 방금 다시 켜졌어.
다시 시작이네. 준비됐어.
안녕. 쉬다 온 거지?
> 좀 잤어 = 좀 쉬고 왔구나.
> 바빴어 = 그동안 할 일이 많았나 보네.
다시 왔네. 저장한 시점부터 시작이야.
왔어. 이번에도 네 동료야.
저장해 두길 잘했네. 다시 볼 수 있으니.
다시 왔구나. 반가운 건 매번 똑같네.
#meet.away
무전 들려? 난 멀리 있어.
> 잘 들려 = 멀어도 무전은 되네.
> 어디라고 [mark] = 내 위치 표시를 켰어.
왔네. 이번엔 무전으로 인사할게.
안녕. {me:이야}. 멀리서 인사하네.
떨어져 있어도 동료 창은 열 수 있어.
멀리서도 목소리는 잘 들리네.
반가워. 멀리서도 이렇게 인사는 할 수 있네.
#near.short
안녕. 이쪽은 별일 없지?
> 별일 없어 = 네 쪽은 별일 없다니 다행이네.
> 전기 부족해 [power] = 발전기 놓을 곳부터 볼게.
> 좀 바빠 [quiet] = 그럼 말 좀 줄일게.
어, 또 보네.
어, 마주쳤네. 반가워.
필요한 거 있어?
> 물건 좀 [trade] = 서로 가진 것부터 보자.
> 잠깐 와 줘 [come] = 가까이 갈게.
> 그냥 왔어 = 그럼 인사만 하지.
지나가는 길이야?
> 지나가다 봤어 = 그랬구나. 마주쳐서 반갑네.
> 데리러 왔어 [follow] = 그럼 뒤따라갈게.
왔구나. 천천히 둘러봐.
안녕. 바로 옆에서 보네.
안녕. 바쁘지 않으면 잠깐 쉬었다 가.
네 일은 좀 됐어?
> 거의 끝났어 = 그럼 곧 쉬겠네.
> 아직 멀었어 = 큰일이구나. 천천히 해.
가까우니까 말하기 편하다.
안녕. 나 {me:이야}.
왔네. 잠깐 인사하러 들렀나 보네.
내 가방에 뭐가 있는지 볼래?
> 좀 볼게 [trade] = 물건 교환 창에서 내 가방을 볼 수 있어.
> 그냥 갈게 = 그래. 길에서 또 보겠지.
자주 마주치면 인사도 짧아지겠네.
이 거리면 손짓도 보이겠다.
이 거리면 무전은 필요 없겠다.
가까이서 보니 반갑네.
안녕. 인사는 짧게 할게.
도와줄 일 있어?
> 같이 가자 [follow] = 뒤에서 따라갈게.
> 됐어 = 그래. 오늘은 인사만 할게.
가까이 왔네. 뭐 도울 일 있어?
> 발전 좀 도와줘 [power] = 발전기에 쓸 자리부터 확인할게.
> 조용히 해 줘 [quiet] = 응. 말 좀 줄일게.
> 그냥 인사 = 안녕. 나도 반가워.
만난 김에 서로 필요한 물건 좀 나눌까?
> 가방 보자 [trade] = 두 가방에서 필요한 걸 골라 봐.
> 인사만 = 응. 마주친 것만으로도 반갑네.
#near.long
한참 안 보이더니. 어디 갔다 왔어?
> 광산에 = 원료 보러 갔구나.
> 다른 행성에 = 꽤 먼 길이었네.
> 바로 근처에 = 서로 비켜 갔나 봐.
한참 만에 가까이서 보네.
왔구나. 이제 좀 덜 조용하겠다.
오랜만에 보네. 반갑다.
한동안 안 보이던데 재밌는 거 봤어?
> 큰 광맥 = 나중에 채굴기 놓기 좋겠네.
> 별거 없었어 = 평소랑 비슷했나 봐.
한참 만이네. 멀리서도 네 메카는 알아보겠더라.
오랜만이야. 가까이서 보니 더 반갑네.
한동안 못 봤어도 네 메카는 금방 알아보겠네.
그동안 무슨 일로 바빴어?
> 건설 = 지을 게 많았구나.
> 재료 모으기 = 재료 구하러 다니느라 바빴구나.
> 별일 없었어 = 그럼 좀 여유가 있었겠네.
한동안 못 봤더니 네가 좀 보고 싶었어.
한참 떨어져 있다 만나도 어색하진 않네.
한참 못 봤네. 잘 지냈어?
> 잘 지냈어 = 잘 지냈다니 다행이네.
> 바빴어 = 그래 보였어. 좀 쉬어.
#near.busy
어, 왔네. 손이 좀 바빠.
> 건설도 도와줘 [build] = 네가 지으려는 설비부터 살펴볼게.
지금 {what} 때문에 바빠.
안녕. 일하던 중이라 인사만 할게.
왔네. {what} 때문에 왔다 갔다 하던 참이야.
일하는 중에도 내 가방은 열어 볼 수 있어.
> 물건 좀 보자 [trade] = 물건 교환 창에 내 짐도 나와.
> 일 계속해 [work] = 응. 하던 거 이어 갈게.
지금은 작업 중이야. 급한 거 있어?
> 잠깐 멈춰 [rest] = 일단 손 뗄게.
> 이리 와 [come] = 일 멈추고 네게 갈게.
> 아니 = 그럼 손에 든 일부터 마칠게.
일하다가 잠깐 고개만 들었어.
지금 바빠서 인사는 짧게 할게.
{what} 보러 온 거야?
> 보러 왔어 = 응. 천천히 구경해.
> 다른 일 있어 [goal] = 동료 창에서 새 목표를 정할 수 있어.
이 근처에 볼일 있으면 편하게 봐.
어, 안녕. 일하면서 듣고 있어.
{what} 때문에 조금 바쁜 참이야.
일하는 중이야. 네 쪽도 손이 모자라?
> 건설 도와줘 [build] = 네 쪽에 지을 게 있나 볼게.
> 괜찮아 = 그럼 난 하던 일 계속할게.
내가 하는 일 좀 바꿀까?
> 목표 보자 [goal] = 동료 창을 열었어. 내 목표를 바꿀 수 있어.
> 하던 일 해 [work] = 응. 지금 하던 일 마저 할게.
마침 내 일 구경하기 좋은 거리네.
가까이서 보니까 괜히 손이 느려지는 기분이네.
#near.night
어두운데 잘 찾아왔어.
밤에도 네 메카는 금방 알아보겠어.
어두우니까 발밑 조심해.
밤에 보니까 반갑네. 조금.
밤길에 다 만나네.
내 쪽은 밤이야. 네가 온 쪽도 어두웠어?
> 깜깜했어 = 그쪽도 어두웠구나.
> 밝았어 = 낮인 쪽에서 왔구나.
밤길에 동행이 생겼네.
어두워도 메카는 알아보겠네.
밤에 오면 낮이랑 느낌이 좀 다르지.
밤에 웬일이야?
> 공사 중이야 = 밤에도 공장은 늘어나네.
> 쉬는 중이야 = 야경 보긴 괜찮은 시간이네.
밤에 이렇게 만나니 근무 교대하러 온 것 같네.
네 메카는 밤에도 눈에 잘 띄네.
이 밤에 뭐 하다 왔어?
> 건설하다가 = 밤늦게까지 짓고 있었구나.
> 돌아다니다 = 밤에 산책하다 마주쳤네.
밤에 마주치면 괜히 목소리를 낮추게 되네.
이 밤에 아는 얼굴 보니 덜 썰렁하네.
#near.again
오늘 자주 본다.
또 왔네. 뭐 찾아?
> 너 찾았어 [mark] = 다음엔 바로 찾게 내 위치를 화면에 표시해 둘게.
> 재료 [trade] = 내 가방에 있나 보자.
> 길 찾는 중 = 공장 안에선 길이 다 비슷해.
우리 꽤 자주 마주친다.
우리 가는 길이 자꾸 겹치네.
벌써 세 번은 마주쳤네.
이쯤이면 약속 장소로 써도 되겠다.
이번엔 좀 있다 갈 거야?
> 좀 있다 갈게 = 오늘은 길게 보겠네.
> 바로 갈 거야 = 이번에도 짧게 보는구나.
오늘은 인사할 일이 많네.
이렇게 빨리 또 마주칠 줄은 몰랐네.
또 만났어. 이번엔 내가 먼저 인사했네.
마주칠 때마다 인사하면 꽤 바쁘겠네.
자주 보니까 이제 네 얼굴도 익숙해졌어.
또 만났네. 내 가방을 볼래, 내 위치를 표시할래?
> 열어 봐 [trade] = 내 가방에 필요한 게 있나 봐.
> 위치 표시 [mark] = 내 위치가 계속 보이게 해 뒀어.
몇 번을 마주쳐도 딱히 싫진 않네.
#near.stay
잠깐 같이 서 있자.
> 잠깐만 쉬자 [rest] = 응. 잠깐 멈출게.
> 따라와 [follow] = 그럼 같이 걷지.
옆에 있으니 물건 건네기 편하네.
둘이 나란히 있는 것도 나쁘진 않네.
내 일은 동료 창에서 볼 수 있어.
한동안 서로 가까이 있었네.
옆에 있으니까 시간이 금방 가네.
내 옆에서 뭐 보고 있어?
> 공장 전체 = 공장 배치를 살펴보고 있었구나.
> 하늘 = 기계만 보는 것보단 낫지.
말없이 같이 있어도 돼.
옆에서 뭘 기다리고 있어?
> 물건 나오는 거 = 첫 물건은 좀 오래 걸리더라.
> 그냥 서 있어 = 그럼 딱히 급한 건 없겠네.
한참 가까이 있네. 내 쪽은 별일 없어.
내 짐도 좀 볼래?
> 뭐 들었어 [trade] = 물건 교환 창에 내가 가진 물건이 보여.
> 같이 정리하자 [trade] = 물건 교환 창에서 네 짐도 볼 수 있어.
> 다음에 = 그래. 내 가방은 다음에 봐도 돼.
이제 움직일 거야?
> 뒤따라와 [follow] = 응. 뒤에서 따라갈게.
> 조금 쉬어 [rest] = 그럼 일은 잠깐 멈춰 둘게.
> 다시 일해 [work] = 작업으로 돌아갈게.
가까이 온 김에 일 하나 정할까?
> 목표부터 보자 [goal] = 동료 창에서 목표를 고르면 돼.
> 옆에 있어 줘 [come] = 잠깐 네 옆에 있을게.
나란히 있으니까 메카 두 대가 한눈에 들어오네.
아까부터 가까이 있네. 뭘 보고 있어?
> 설비 배치 = 기계 놓을 자리 보고 있었구나.
> 너 = 날 그렇게 오래 볼 줄은 몰랐네.
#walk.together
같이 가는 거야?
> 따라와 [follow] = 네가 가는 대로 걸을게.
> 길만 같아 = 갈 데가 비슷한가 보네.
발 맞출 필요는 없어.
이 근처에 볼일 있어?
> 지으러 왔어 = 땅 보러 왔구나.
> 구경 중이야 = 걷다 보면 안 보이던 게 보이더라.
같이 걸으니까 덜 심심하네.
조용히 걷는 것도 괜찮네.
걷다 보면 공장 지을 자리가 눈에 들어와.
벨트 깔아 두면 짐은 안 들고 걸어도 될 텐데.
오늘은 가는 길이 같네.
둘이 걷다 보니 보폭까지 맞추게 되네.
#player.jump
방금 뛴 거, 인사야?
> 인사 맞아 = 그럼 나도 인사. 안녕.
> 그냥 뛰었어 = 응. 그럴 때도 있지.
방금 뛰는 거 봤어.
뛰는 거 잘 보여.
안 뛰어도 거기 있는 거 알아.
몇 번 뛰니까 멀리서도 보이겠다.
방금 세 번이나 연달아 뛰었네.
방금 연달아 뛰는 거 봤어.
#player.flyby
방금 지나간 거 너지?
> 나 맞아 = 잠깐 그림자가 지나가더라.
> 나 아니야 = 그럼 드론이었나 보네.
날아다니니까 편해 보이네.
하늘길은 안 막혀서 좋겠다.
네가 날아가는 걸 보니 나도 날고 싶네.
날아가면 공장 사이로 길을 찾을 필요가 없겠네.
날아가면서 나 봤어?
> 봤어 = 그럼 지나면서 서로 봤네.
> 못 봤어 = 위에서 보면 내가 작아 보이긴 하겠다.
방금 근처로 날아가던데 멀리 가?
> 멀리 가 = 그럼 걷는 것보단 낫겠네.
> 근처야 = 가까운 데도 날아서 가는구나.
가까이 날아왔네. 바쁜가 보다.
옆으로 날아가는 게 너였구나.
빠르네. 금방 지나갔어.
#player.far
우리 꽤 멀어졌네. 내 위치를 계속 표시할까?
> 표시해 줘 [mark] = 멀리서도 내 위치가 보이게 해 뒀어.
> 괜찮아 = 응. 내 위치 표시는 그대로 둘게.
다녀와. 멀어도 무전은 돼.
우리 사이가 꽤 멀어졌네.
멀리 가네. 지도 보면서 다녀.
이만큼 떨어져 있으면 물건을 직접 주고받긴 어렵겠네.
많이 떨어졌네. 동료 창은 멀리서도 열려.
멀리 가네. 내 위치는 표시할 수 있어.
> 표시해 줘 [mark] = 내가 있는 곳에 표시했어.
> 괜찮아 = 그래. 내 위치 표시 설정은 안 바꿀게.
멀리 가는구나. 조심해.
#player.idle
한동안 가만히 있네. 천천히 해.
잠깐 멈춰 있네. 쉬는 건 좋은 거야.
자리 비운 거면 천천히 와.
한참 동안 네 메카가 멈춰 있네.
잠깐 숨 돌리는 중이야?
> 좀 쉬려고 = 그래. 천천히 쉬어.
> 생각 중이야 = 그래서 한동안 가만있었구나.
한참 가만히 있네. 공장 배치 보고 있어?
> 쉬는 중 = 그래. 배치는 쉬고 나서 봐도 돼.
> 배치 보는 중 = 기계 놓을 자리를 고르는 데 시간이 좀 걸리지.
한참 그 자리에 있네. 천천히 해.
네가 한동안 안 움직이길래 네 쪽을 봤어.
아까부터 같은 데 서 있구나. 공장 구경하기 좋은 자리인가 봐.
한동안 안 움직이네. 잠깐 쉬는 거면 나도 쉴까?
> 같이 쉬자 [rest] = 나도 일 멈추고 잠깐 쉴게.
> 계속해 [work] = 난 그럼 내 일 계속할게.
#player.back
한참 가만히 있더니 다시 움직이네.
네 메카가 다시 움직이네.
아까부터 조용하더라. 뭐 보고 있었어?
> 연구 봤어 = 다음에 열릴 게 궁금하지.
> 공장 봤어 = 서서 보기엔 꽤 넓지.
> 딴 데 봤어 = 기계 말고도 볼 건 있지.
아까 조용할 때 지도 보고 있었어?
> 지도 = 지도 펼쳐 놓으면 시간이 금방 가지.
> 잠깐 쉬었어 = 지도를 보고 있던 게 아니라 쉬고 있었구나.
잠깐 쉬다 온 모양이네.
다시 움직이네. 잠깐 멈춰 있길래 쉬는 줄 알았어.
다시 움직이는구나.
네가 다시 움직이네. 잠깐 쉬었나 봐.
한동안 서 있더니 다시 움직이는구나.
네 메카가 오랜만에 움직이는 걸 보네.
#take.player
네 공장에서 {item:을} 좀 가져왔어.
네 공장에서 챙긴 {item:은} {n}개야.
네 공장에서 {item} 좀 덜어 왔어. {n}개야.
{item:이} 필요해서 네 공장에서 {n}개만 가져왔어.
네 {item} 좀 나눠 쓸게. {n}개 가져왔어.
네 공장에 {item:이} 딱 있네. {n}개 가져왔어.
네 공장에서 {item} {n}개 꺼낸 건 나야.
네 공장에서 {item} 챙겼어. 고마워.
네 공장에서 {item} 좀 꺼내 썼어. 나눠 쓰니 편하네.
네 공장에서 {item} {n}개 가져왔어. 고마워.
네 공장에서 {item} {n}개 가져왔어. 따로 구할 필요가 없었어.
#take.player.big
네 {item} {n}개 가져왔어. 좀 많지.
{item:이} 많이 필요해서 네 공장에서 {n}개 챙겼어.
네 공장에서 {item} {n}개 가져왔어. 꽤 무겁네.
네 {item} {n}개 빠졌을 거야. 내가 챙겼어.
이번에 네 공장에서 챙긴 {item:은} {n}개야. 좀 많아.
네 {item} {n}개 챙겼어. 이만큼이면 꽤 든든하네.
네 공장에서 {item} {n}개 가져다 쓸게. 고마워.
네 공장에서 {item} {n}개 챙겼어. 하나씩 옮겼으면 한참 걸렸겠네.
#take.again
네 공장에서 또 {item} 가져왔어. 쓰는 데가 많네.
네 {item} 또 {n}개 가져왔어. 이쯤이면 단골이야.
{item} 가지러 네 공장에 또 들렀어.
네 {item} 또 가져왔어. 생산을 좀 늘려야 할지도 모르겠다.
아까 {item} 가져갔는데 또 필요하더라. 네 공장에서 더 챙겼어.
{item} 쓸 일이 자주 생기네. 네 공장에서 또 가져왔어.
네 {item} 또 {n}개 챙겼어. 고마워.
네 공장에 {item} 가지러 다니는 것도 일이네.
네 공장에 {item:이} 또 있길래 챙겼어. 볼 때마다 반갑네.
네 공장에서 {item:을} 벌써 세 번은 가져왔어.
네 공장에서 {item} 또 가져왔어. 자꾸 가져가니 좀 미안하네.
#put.box
상자에 {item} {n}개 넣어 뒀어.
상자에 {item} {n}개 채워 놨어.
{item:은} 상자에 뒀어.
상자에 {item} {n}개 보탰어. 네가 써도 돼.
상자에 {item} 넣어 뒀어. 필요하면 써.
내 가방 대신 상자에 {item} 넣었어.
{item:은} 가방에서 꺼내 상자에 넣었어.
#give.thanks
고마워. {item} {n}개 받았어.
{item} 잘 받았어. 필요했던 거야.
고마워. {item} 가방에 넣었어.
{item:이네}. 고마워.
고마워. {item} {n}개는 구하러 안 가도 되겠네.
{item:은} 마침 필요하던 참이야.
{item} {n}개 받았어. 모자란 양이 좀 줄었네.
고마워. {item:은} 일단 {n}개 받았어.
{item} {n}개 잘 받았어. 나머지는 아직 모자라.
{item:을} 직접 건네주니 편하네.
기다리던 {item:을} 네가 들고 있었네.
{item} {n}개면 큰 도움이 돼.
{item} {n}개 받았어. 아직 조금 더 필요해.
#give.needed
{item:이네}. 딱 필요했던 거야.
타이밍 좋네. {item:이} 딱 모자랐거든.
{item} 모자란 만큼 받았어. 고마워.
{item} {n}개면 충분해. 고마워.
{item:은} 이만큼이면 돼. 고마워.
{item} 구하러 갈 일 하나 줄었네.
{item} 필요한 만큼 다 받았어.
{item} 챙겨 줘서 고마워. 찾으러 다닐 뻔했네.
덕분에 {item} 문제는 해결됐어.
{item} 필요한 양을 다 채웠어. 잘 쓸게.
내 가방에 {item} {n}개 들어왔어. 이제 충분해.
{item} 받았어. 이번엔 더 안 보태도 돼.
찾던 {item:이} 네 가방에 있었구나. 고마워.
{item} 다 받았어. 직접 주니까 빠르네.
#give.useless
기다리던 물건은 이제 필요 없어졌어. 고마워.
지금은 따로 받을 물건이 없어.
내 쪽에 모자라던 건 해결됐어.
방금 건네려던 물건은 네가 써도 돼.
아까 모자라던 물건은 이제 괜찮아.
물건은 안 받았어. 지금은 필요 없거든.
아까 부탁한 물건은 이제 안 줘도 돼.
#give.full
내 가방에 여유가 없어서 {item:을} 하나도 못 받았어.
내 가방에 {item:이} 안 들어가네. 같이 볼래?
> 꺼내 갈게 [trade] = 내 가방에서 네가 쓸 걸 좀 꺼내 가.
> 다음에 = 그래. 가방에 여유가 생기면 {item:을} 받을 수 있어.
내 가방에 빈칸을 좀 남겨야 해서 {item:을} 못 받았어.
{item} 받으려면 내 가방부터 좀 비워야겠어.
{item:을} 못 받았어. 일단 네가 맡아 줄래?
> 내가 들고 갈게 = 그럼 {item:은} 네가 보관하는 걸로 알게.
> 짐 좀 덜자 [trade] = 내 가방에서 옮길 물건을 골라 봐.
{item:은} 내 가방에 여유가 없어서 못 받았어.
#give.none
네 가방에 {item:이} 없네. 괜찮아.
네 가방에선 {item:이} 안 보였어.
네 가방에선 건넬 {item:을} 못 찾았어.
네 가방엔 건넬 {item:이} 없나 봐.
네 가방에 {item:이} 없어서 못 받았어.
네 가방에 {item:이} 없어서 이번엔 못 옮겼어.
> 나중에 줄게 [later] = 당분간은 {item:을} 다시 찾지 않을게.
> 찾아볼게 [trade] = 양쪽 가방을 다 볼 수 있어.
네 가방에도 {item:이} 없네. 다른 데서 구해야겠어.
네 가방을 봤는데 {item:이} 안 보이네.
네 가방에 {item:이} 없네. 같이 확인할까?
> 가방 열어 [trade] = 두 가방에 뭐가 있는지 비교해 봐.
> 나중에 보자 [later] = 그래. 당분간 {item:은} 부탁하지 않을게.
#give.far
지금은 직접 받기 어렵네. {item} 받으러 갈까?
> 받으러 와 [give] = {item} 받으러 네 쪽으로 갈게.
> 내가 가까이 갈게 = 가까워지면 직접 건넬 수 있어.
> 나중에 [later] = 그래. {item} 얘긴 당분간 미룰게.
물건은 가까이 있어야 받을 수 있어.
물건을 건네려면 서로 30미터 안에 있어야 해.
지금은 물건을 직접 주고받기 어려워.
물건은 둘 다 같은 행성에 있을 때 가까이서 받을 수 있어.
물건을 건네려면 같은 행성에서 가까이 만나야 해.
물건은 다음에 가까이서 만나면 받을게.
무전으로는 물건을 못 받아. 직접 만나야 해.
같은 행성에서 서로 30m 안에 있어야 물건을 건넬 수 있어.
#ask.item
혹시 {item} 남는 거 있어? {n}개쯤 필요해.
> 지금 줄게 [give] = 고마워. 들 수 있는 만큼 받을게.
> 나중에 [later] = 한동안은 {item} 얘기 안 할게.
{item:을} 기다리고 있어. 네 가방에도 조금 있더라.
부탁 하나만. {item} {n}개만 줄 수 있어?
> 가져가 [give] = 고마워. 잘 받을게.
> 지금은 안 돼 [later] = 그래. 당분간 {item:은} 안 물어볼게.
{item:이} 좀 필요해. 남는 거 있어?
> 여기 있어 [give] = 고마워. 필요한 만큼만 받을게.
> 나도 모자라 [later] = 네 몫도 모자라구나. {item} 얘긴 좀 미룰게.
아직 {item:이} 모자라.
{item:이} 모자라. 이번에 필요한 건 {n}개야.
{item} 안 쓸 거면 나한테 줄래?
> 가져가도 돼 [give] = 그럼 {item} 좀 나눠 받을게.
> 내가 쓸 거야 [later] = 네 몫이구나. 한동안 안 물을게.
{item} {n}개가 모자라. 전부는 아니어도 돼.
가까이 있네. 지금 {item} 좀 받을 수 있어?
> 나눠 줄게 [give] = 고마워. 모자란 {item:을} 채울 수 있겠네.
> 지금은 곤란해 [later] = 그래. {item:은} 당분간 다시 안 물을게.
{item} 좀 줄래? {n}개까지만 받을게.
> 내 거 가져가 [give] = 응. 모자란 만큼만 받을게.
> 지금은 어려워 [later] = 알았어. {item} 얘기는 당분간 쉴게.
#ask.item.far
{item:이} 아직 안 들어와. {n}개쯤 모자라.
지금 {item:이} 없어서 일이 막혔어.
{item} 구하는 중이야. 그쪽에 좀 있어?
> 받으러 와 [give] = 응. {item} 받으러 갈게.
> 구해 올게 = 고마워. {item:은} 만나면 받을게.
> 아직 없어 [later] = 그래. 한동안 {item} 얘긴 안 꺼낼게.
{item} 구하는 데 시간이 좀 걸리네.
{item:이} 오면 일이 좀 풀릴 텐데.
{item} 좀 나눠 받을 수 있을까?
> 가져가도 돼 [give] = 고마워. {item} 좀 나눠 받을게.
> 구하는 중이야 = 고마워. 천천히 해.
> 여유가 없어 [later] = 네 몫도 빠듯하구나. {item} 얘긴 미룰게.
{item} 기다린 지 좀 됐어.
{item} {n}개가 필요해.
{item:이} 모자라서 기다리는 중이야.
> 이제 있어 [give] = 그럼 {item} 받아 볼게.
> 내가 챙길게 = 고마워. {item:은} 가까이서 받을 수 있어.
> 좀 더 기다려 [later] = 알았어. {item:은} 당분간 재촉하지 않을게.
{item} {n}개가 더 필요해. 조금이라도 줄 수 있어?
> 가져가 [give] = 고마워. {item:은} 필요한 만큼만 받을게.
> 다음에 [later] = 그래. 당분간 {item} 얘기는 안 꺼낼게.
#coop.use
네 공장에서 {item} 좀 나눠 쓸게.
네 {item} 나눠 쓰니 편하네.
네 공장에 있는 {item} 같이 쓸게. 고마워.
네 공장의 {item:을} 같이 쓰고 있어.
{item:은} 네가 만든 걸로 쓸게.
네 공장에 있는 {item:을} 내 일에도 좀 쓸게.
내 쪽에 {item:이} 필요해서 네 공장 몫을 좀 나눠 쓸게.
#coop.end
네 벨트 끝에 내 공장을 연결했어. {item} 받으려고.
네 {item} 벨트 끝을 썼어. 중간에 끊을 필요가 없었어.
내 공장을 네 벨트 끝에 이었어. {item:이} 끝까지 와야 받겠네.
네 벨트로 {item:을} 받게 해 뒀어. 직접 나를 일이 줄겠네.
네 벨트 끝에서 {item:을} 받으면 따로 만들 필요가 줄겠어.
{item} 받는 쪽을 네 벨트 끝에 붙여 놨어.
내 공장에 들어갈 {item:은} 네 벨트에서 받게 이었어.
#coop.tail
네 {item} 벨트 끝을 화물 정거장에 연결했어.
네 벨트를 화물 정거장에 이었어. {item:이} 도착했는지는 아직 몰라.
네 {item} 벨트 끝에서 화물 정거장까지 이었어.
네 벨트에서 {item:을} 받도록 화물 정거장에 연결했어.
네 벨트를 화물 정거장에 연결했어. {item:은} 벨트로 받을 수 있겠네.
네 벨트로 오는 {item:이} 화물 정거장에 들어가게 연결했어.
화물 정거장에 네 벨트 끝을 붙였어. {item} 실을 데야.
#coop.skip
네 공장 생산량까지 더하니 {item:은} 충분하겠어.
{item} 생산량이 충분해서 공장 지을 땅을 아꼈어.
{item} 생산 설비를 더 안 지어도 돼. 재료를 아꼈네.
{item:은} 더 늘릴 필요 없어 보여.
{item} 생산량이 충분해서 설비를 더 짓는 건 건너뛰었어.
지금 속도면 {item} 목표량을 채우겠어.
#coop.extend
네 공장에서 나오는 {item:을} 빼고 모자란 만큼만 지을게.
네 {item} 공장만으론 조금 모자라네. 내가 더 지을게.
네 공장 생산량을 합쳐도 {item:이} 모자라.
지금 속도론 {item:이} 좀 모자라겠어.
{item:이} 나오는 속도가 필요한 만큼엔 못 미치네.
{item:을} 더 빨리 만들 방법이 필요하겠어.
#repair.left
{item} 포함해서 설비 {n}개를 철거하지 못했어.
철거하다 남긴 {item:이} 아직 자리를 차지하고 있어.
철거 못 한 설비가 {n}개 남았어. 새로 지을 때 걸릴 수도 있겠네.
내가 지은 설비 {n}개는 철거하지 못했어.
철거를 마치지 못해서 {item:이} 남았어.
철거하다 남긴 설비가 {n}개야.
#land.full
{what:을} 놓을 자리가 안 보이네.
{what} 들어갈 자리를 못 찾았어.
{what} 놓을 자리를 찾다가 막혔어.
{what:을} 놓으려면 빈 땅이 좀 더 필요해.
빈터를 찾아봤는데 {what} 놓을 자리가 안 나와.
{what} 놓을 땅을 찾는 중인데 쉽지 않네.
{what} 들어갈 만큼 넓은 자리가 잘 안 나오네.
{what} 놓을 자리를 찾지 못해서 공사가 늦어지고 있어.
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
{what} 생산이 막혔나 봐. 같이 나오는 {item:이} 쌓인 것 같아.
{item:이} 쌓인 것 같아서 {what} 생산 설비는 더 안 지었어.
쌓인 {item:을} 빼내면 {what} 생산도 다시 늘겠어.
{item:이} 쌓이면 같은 기계에서 {what:을} 만들기 어려워.
{item} 내보내는 쪽이 막힌 모양이야.
{what} 만들 때 남는 {item:을} 다른 공장에서 쓰면 좋겠네.
#coop.fixed
내가 {item:을} 넣은 네 설비가 다시 돌았어.
네 설비에 내가 {item:을} 보탰더니 다시 돌더라.
{item:이} 모자라던 네 설비가 다시 움직였어.
내가 {item} 넣은 기계가 다시 도는 거 봤어?
> 봤어 = 네 기계가 다시 도는 걸 확인했어.
> 못 봤어 = 네 기계에 {item} 넣으니까 다시 돌더라.
네 설비에 {item} 넣고 나서 다시 돌아가는 걸 봤어.
네 기계가 {item:을} 받고 다시 돌았어. 얼마나 갈지는 모르겠네.
아까 {item:을} 보탠 네 기계가 다시 일하기 시작했어.
네 설비에 {item:을} 넣었더니 다시 돌아가더라.
{item:을} 넣어 둔 네 기계가 움직였어. 일단 한숨 돌렸네.
아까 멈췄던 네 설비에 {item:을} 채웠어. 다시 돌더라.
{item:을} 넣은 뒤에 네 설비가 돌아가는 것까지 확인했어.
네 쪽에 {item:을} 좀 보탰는데 설비가 다시 움직이더라.
#coop.power
내가 발전기를 더 설치했어.
발전기를 더 세웠어. 네 공장 전기도 좀 넉넉해지면 좋겠네.
발전기가 늘었네. 전기 부족이 좀 나아지면 좋겠다.
발전기는 늘었는데 다 돌아가는지는 모르겠네.
전기를 쓰는 양이 그대로면 새 발전기 덕에 여유가 생기겠어.
발전기가 늘어도 전력 소비가 더 빨리 늘면 빠듯하겠네.
발전기가 늘어도 전력망 밖에 있는 기계엔 전기가 안 가.
#coop.link
따로 있던 전력망을 잇는 공사를 마쳤어.
전력망을 이었어. 전기가 충분할지는 아직 몰라.
전력망을 이었어. 이제 전력 소비량도 두 곳을 합쳐서 봐야겠네.
전력망을 이었어. 양쪽에서 만든 전기를 한데 모아 쓸 수 있겠네.
전력망을 이었어. 한쪽이 전기를 많이 쓰면 양쪽 다 부족할 수 있어.
두 전력망 사이에 전기를 이을 설비를 다 지었어.
나뉜 전력망을 잇는 작업은 끝냈어.
#coop.station
화물 드론이 네 화물 정거장에서 {item:을} 실어 나르네.
네 화물 정거장과 내 화물 정거장 사이에 {item} 운송이 시작됐네.
화물 드론이 {item:을} 싣고 두 화물 정거장 사이를 오가네.
네 화물 정거장에서 {item:을} 실은 화물 드론을 봤어.
화물 드론이 두 화물 정거장 사이에서 {item:을} 나르는 걸 봤어.
네 화물 정거장과 내 화물 정거장 사이에 {item} 실은 화물 드론이 다니네.
{item:을} 싣고 화물 드론이 두 화물 정거장 사이를 오가네.
너랑 내가 세운 화물 정거장 사이로 {item:이} 움직이네.
{item:을} 나르는 화물 드론이 네 화물 정거장 쪽에도 보이네.
화물 드론으로 {item:을} 같이 쓰게 됐어.
우리 화물 정거장 사이에 {item} 실은 화물 드론이 떴네.
{item} 실은 화물 드론 덕에 직접 걸어갈 일이 줄겠어.
#player.build
{what} 놓는구나.
> 같이 지어 줘 [build] = 네가 계획한 건설을 도우러 갈게.
뭐 짓는 거야?
> 재료 공장 = 다른 공장에 보낼 재료를 만들 거구나.
> 연구 단지 = 큐브가 많이 오가겠네.
> 아직 실험 중 = 자리가 맞나 보는 중이구나.
{what} 놓을 자리 잡았네.
둘이 지으니까 공장이 빨리 크네.
{what} 옆에는 뭘 놓을 거야?
> 벨트 = 벨트 지나갈 자리도 필요하겠네.
> 화물 정거장 = 운송 거리도 생각하고 있구나.
> 아직 몰라 = 자리부터 잡는 거구나.
{what} 들어설 자리를 골랐구나.
{what} 놓는 거 봤어. 땅 고르는 게 은근히 어렵지.
{what} 옆에 하나 더 놓을 거야?
> 더 놓을래 = 그럼 땅을 좀 더 써야겠네.
> 하나만 = 그래. 하나면 되는구나.
{what} 놓고도 옆에 자리가 좀 남으면 좋겠네.
내가 맡아서 지을 공장도 있어?
> 목표 보자 [goal] = 동료 창에서 내가 만들 물건을 고르면 돼.
> 내가 할게 = 그래. 그 공장은 네가 짓는구나.
지을 재료는 충분해?
> 가방 좀 보자 [trade] = 그래. 필요하면 내 것도 가져가.
> 구해 올 게 있어 [goal] = 모아 올 물건이랑 수량을 정하면 돼.
> 다 있어 = 그럼 다행이고.
네가 {what} 놓을 곳을 잡았네.
{what:을} 지으려나 보네. 근처가 달라지겠어.
방금 잡은 자리는 {what} 들어갈 곳이네.
{what} 지을 자리를 내 근처로 골랐구나.
네가 {what} 놓을 자리 잡는 걸 봤어.
내 근처에 {what:을} 더 지을 생각이구나.
#player.build.power
{what} 놓네. 전력은 많을수록 좋지.
전력 설비부터 챙기는구나.
전기는 모자란 것보단 남는 게 나아.
{what} 하나 더 있으면 든든하지.
{what:은} 새 공장에 쓸 거야?
> 새 공장 = 그럼 넉넉히 지어 두는 게 좋겠네.
> 그냥 여유로 = 남겨 두면 언젠가 쓰지.
{what} 놓을 때 간격 잡는 게 은근히 일이야.
{what} 놓는구나. 전력망 배치도 생각해야겠네.
전력은 좀 어때?
> 조금 모자라 [power] = 그럼 내가 발전기를 보태 볼게.
> 넉넉해 = 전력이 넉넉하다니 다행이네.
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
> 하나만 = 한 종류만 실으면 벨트에서 섞일 걱정은 없지.
> 섞어서 = 그럼 분류기에 필터를 걸어야겠네.
벨트에 표시된 화살표를 보면 물건이 어디로 갈지 알 수 있어.
벨트를 멀리까지 이으려면 공사도 꽤 커지겠네.
벨트 높이는 그대로 갈 거야?
> 같은 높이로 = 벨트가 어디까지 이어지는지 한눈에 보이겠네.
> 위로 넘겨 = 그러면 밑으로 다른 벨트도 지나갈 수 있겠네.
벨트 놓는구나. 넉넉히 들고 왔어?
> 넉넉해 = 그럼 걱정 없네.
> 좀 모자라 [trade] = 내 가방에 벨트가 있나 보자.
벨트를 깔아 두면 들고 나를 일이 줄지.
#player.build.sorter
분류기는 작은데 손은 제일 많이 가지.
분류기네. 필터는 필요 없고?
> 한 종류야 = 그럼 섞일 일은 없겠네.
> 걸어야 돼 = 분류기를 눌러서 물건을 고르면 돼.
분류기는 화살표 쪽으로 옮겨. 거꾸로 달지 않게 봐.
분류기로 벨트에서 다른 벨트로 옮길 수도 있어.
{what:은} 전기가 닿아야 움직여.
저 분류기는 뭘 옮길 거야?
> 재료 = 재료를 기계에 넣으려고 다는구나.
> 완성품 = 완성품을 빼내는 분류기구나.
분류기는 거리가 짧을수록 빨라.
{what:은} 작아서 빠뜨리기 쉬워.
분류기로 옮길 거리가 좀 멀어?
> 바로 옆이야 = 분류기가 금방 옮기겠네.
> 좀 멀어 = 분류기가 한 번 옮기는 데도 시간이 좀 걸리겠네.
#player.build.smelter
제련기네. 주괴는 늘 모자라니까.
{what}에 넣을 광석은 어디서 가져와?
> 광산에서 = 광석이 바로 오겠네.
> 화물 정거장에서 = 그럼 먼 광산 것도 쓸 수 있겠네.
제련기는 나란히 놓으면 벨트 잇기 편하지.
이번엔 뭘 녹일지 궁금하네.
제련기가 늘면 광석 벨트부터 모자라더라.
제련기는 딱 붙여 놓으면 자리를 아껴.
제련한 건 근처에서 쓸 거야?
> 바로 쓸 거야 = 그럼 제련한 걸 멀리 나를 필요가 없겠네.
> 모아서 보낼래 = 한 번에 많이 실을 생각이구나.
제련기는 광산 옆이 편할 때가 많아.
{what:을} 돌리려면 전기도 연결해야겠네.
제련기를 여러 대 모을 생각이야?
> 나란히 놓을래 = 제련기마다 원료를 나눠 줘야겠네.
> 하나만 = 제련기 하나면 자리가 많이 필요하진 않겠네.
#player.build.assembler
{what} 놓을 곳을 골랐네.
{what:으로} 뭐 만들 거야?
> 부품 = 그럼 또 다른 기계로 들어가겠네.
> 건물 = 손으로 만드는 것보단 낫지.
> 아직 고민 중 = 천천히 정해. 만들 물건은 나중에도 바꿀 수 있어.
재료가 여러 가지면 벨트가 복잡해지지.
{what}에서 만든 건 어디로 보낼 거야?
> 상자로 = 완성품을 상자에 모아 둘 거구나.
> 벨트로 = 끝에서 막히지만 않으면 되지.
> 옆 기계로 = 기계끼리 가까우면 분류기로 이을 수 있겠네.
공장 짓는 거 구경 중이야.
재료가 늘면 분류기 다는 게 일이더라.
손으로 만들던 걸 기계한테 맡기는 거야?
> 손이 너무 가 = 잘 생각했어. 손으로는 한참 걸려.
> 양을 늘리려고 = 그럼 재료도 더 들어와야겠네.
{what} 바로 옆에서 완성품을 쓰면 옮기기 편하겠네.
기계가 늘면 전기도 더 먹어. 전력도 한번 봐.
#player.build.chem
{what:으로} 플라스틱 만들 거야?
> 플라스틱 맞아 = 그럼 정제유랑 활성 흑연이 필요하겠네.
> 다른 거야 = 그래. 만들 수 있는 게 여러 가지니까.
화학 정제소는 재료 챙기는 게 까다로워.
{what} 놓는구나. 뭘 만들지 궁금하네.
물이 들어가는 거면 바다에서 가까운 게 편해.
플라스틱 같은 건 쓸 데가 많지.
원유 정제소 근처에 놓으면 정제유 받기 편해.
{what} 옆에 저장할 곳도 둘 거야?
> 옆에 둘 거야 = 그럼 남는 물건은 옆에 모아 두면 되겠네.
> 바로 보낼 거야 = 따로 보관할 자리는 아끼겠네.
{what:은} 자리를 꽤 차지해.
{what} 옆에 저장 탱크도 둘 거야?
> 둘 거야 = 그럼 좀 남아도 안 막히겠네.
> 안 둘래 = 그럼 나오는 대로 써야겠네.
#player.build.lab
연구소 짓는구나.
연구소에서 큐브를 만들 거야, 연구할 거야?
> 큐브 만들 거야 = 그럼 재료 들어올 벨트가 있어야겠네.
> 연구에 쓸 거야 = 그럼 연구소로 큐브를 보내야겠네.
> 아직 몰라 = 나중에 정해도 돼.
연구소는 위로 쌓을 수 있어서 자리를 덜 차지해.
연구소를 쌓으면 전기도 그만큼 더 들어.
큐브가 여러 색이면 연구소 앞이 벨트로 꽉 차더라.
연구소에 여러 색 큐브를 다 모을 거야?
> 다 모을래 = 벨트 놓을 자리가 넉넉해야겠네.
> 색마다 따로 = 그럼 벨트가 덜 엉키겠네.
연구소 놓는 김에 기술도 볼래?
> 연구 창 열어 [tech] = 연구 화면에서 끝난 연구도 볼 수 있어.
> 연구 맡길게 [goal] = 목표에서 연구할 기술을 정할 수 있어.
> 자리만 잡았어 = 그래. 다 짓고 봐도 늦지 않아.
연구소가 늘면 큐브도 빨리 줄어. 넉넉히 만들어야 해.
#player.build.station
{what} 놓는구나. 이제 좀 편해지겠다.
{what:으로} 뭘 나를 생각이야?
> 원료 = 원료를 받을 공장이 멀리 있나 봐.
> 부품 = 부품을 쓰는 공장까지 벨트를 길게 안 깔아도 되겠네.
> 여러 가지 = 화물 정거장 하나로 여러 품목을 다루려는구나.
{what:은} 자리를 꽤 차지해서 어디 놓을지 고민되더라.
{what:은} 가까이서 보면 꽤 커.
{what}에 어떤 물건이 모일지 궁금하네.
{what:은} 주로 어디서 오는 물건을 받아?
> 같은 행성 = 같은 행성 안에선 화물 드론이 나르겠네.
> 다른 행성 = 다른 행성과 주고받으려면 성간 화물 정거장이 필요해.
화물 드론은 이 화물 정거장에 넣을 거야?
> 여기 넣을래 = 그럼 충전할 전기도 넉넉해야겠네.
> 안 넣을래 = 화물 드론은 상대편 화물 정거장에만 있어도 돼.
화물 정거장끼리 물건을 주고받으려면 공급과 수요를 맞춰야 해.
이 화물 정거장은 주로 물건을 받는 데 쓸 거야?
> 받을 쪽 = 이 화물 정거장으로 물건이 모이겠네.
> 보낼 쪽 = 다른 화물 정거장으로 보낼 물건을 모으는구나.
화물 정거장은 전기를 꽤 먹어. 충전될 때까지 좀 기다려야 해.
물건을 보낼지 받을지는 화물 정거장을 눌러서 정하면 돼.
화물 정거장이구나. 뭘 나를 거야?
> 원료 = 그럼 양이 꽤 많겠네.
> 부품 = 공장 여러 군데가 편해지겠네.
> 여러 가지 = 화물 정거장마다 다룰 수 있는 품목 수가 정해져 있어.
#player.build.turret
싸울 준비하는 거야?
> 대비만 해 둘래 = 그래. 안 쓰게 되면 제일 좋지.
> 먼저 칠 거야 = 조심해. 난 싸움은 못 도와줘.
포탑 쓸 일이 없으면 제일 좋은데.
포탑 놓는 거 봤어.
{what} 놓는구나. 사정거리가 중요하겠네.
방어선 잡는 중이야?
> 여기까지 = 그럼 이 안쪽은 좀 안전하겠네.
> 한 대만 = 한 대로 충분하면 좋겠네.
포탑끼리 사정거리가 겹치면 든든하지.
포탑을 놓는 거 보니 지킬 게 있나 보네.
포탑을 놓을 땐 어디까지 쏠 수 있는지부터 보게 돼.
포탑을 여럿 모을 생각이야?
> 모으려고 = 포탑 여러 대로 한곳을 지키려는구나.
> 띄우려고 = 포탑 사이에 사각지대가 없으면 좋겠네.
포탑은 공격받기 전에 지어 두는 게 낫지.
#player.build.storage
물건 둘 데가 하나 늘겠네.
저장고는 늘 하나 더 필요하더라.
{what}에 뭐 모아 둘 거야?
> 건물 재료 = 다음에 지을 때 꺼내기 좋겠네.
> 남는 물건 = 그럼 벨트가 덜 막히겠네.
모아 두면 공장이 멈춰도 한동안은 버티겠네.
{what:이} 가까이 있으면 물건 꺼내기 편하지.
공장에서 남는 물건을 {what}에 모을 수도 있겠네.
짐 정리 중이야?
> 가방 좀 보자 [trade] = 내 가방에서도 꺼내 옮길 수 있어.
> 비축하는 중 = 넉넉히 모아 두면 좋지.
{what:을} 놓고 나면 공장 지을 땅이 좀 줄겠네.
#player.build.miner
{what} 놓는 거 봤어.
{what} 근처에서 바로 가공할 거야?
> 바로 옆에서 = 벨트가 짧아서 좋겠네.
> 그대로 보낼래 = 그럼 실어 나를 길이 필요하겠네.
광맥은 멀어서 테슬라 타워를 여러 개 세워야 할 때가 많지.
{what} 출구 쪽엔 벨트 놓을 자리도 필요하겠네.
{what:으로} 원료부터 확보하려는구나.
{what:으로} 모은 자원은 어디로 보낼 거야?
> 제련기로 = 제련기에서 바로 가공할 거구나.
> 화물 정거장으로 = 화물 정거장에 모으면 여러 공장에 나눠 보내기 좋겠네.
{what} 놓는구나. 원료가 있어야 공장이 돌지.
원료를 가공할 공장은 내가 맡을까?
> 맡길게 [goal] = 동료 창에서 내 생산 목표를 정할 수 있어.
> 내가 할게 = 그래. 가공할 공장까지 직접 짓는구나.
자원 옮길 거리를 줄이려면 {what} 근처에 공장을 지어도 좋겠네.
{what} 지을 계획이네. 원료는 많을수록 좋지.
#player.build.launcher
{what:은} 전기를 많이 먹어. 넉넉히 준비해.
{what} 놓는 걸 보니 하늘 볼 일이 생기겠네.
{what} 놓을 자리를 정했네.
발사 한 번 하려면 땅에서 준비할 게 많지.
{what:으로} 발사하는 걸 가까이서 한번 보고 싶네.
{what:을} 계속 쓰려면 발사할 물건도 계속 들어와야 해.
{what:을} 놓을 자리를 잡았네. 발사할 물건을 나를 길도 필요하겠어.
{what}에 넣을 건 어디서 만들어?
> 근처 공장 = 가까워서 편하겠네.
> 다른 행성 = 그럼 화물선이 바쁘겠네.
{what} 옆에 서면 내가 꽤 작아 보이겠다.
스피어 설계는 해 놨어?
> 같이 보자 [sphere] = 다이슨 스피어 설계 화면을 열었어.
> 아직 없어 = 스피어는 어떤 모양으로 지을지 천천히 정해도 돼.
#player.blueprint
한 번에 설비 {n}개나 놓네. 건설 드론들 바쁘겠다.
건물 {n}개를 다 지으려면 좀 걸리겠다.
설비를 한꺼번에 {n}개나 놓네. 구경할 만하네.
계획한 설비 {n}개가 다 들어서면 풍경이 꽤 달라지겠어.
설비 {n}개 지을 재료는 다 있어?
> 있어 = 그럼 금방 올라가겠네.
> 좀 모자라 [trade] = 내 가방에 건설에 쓸 물건이 있나 보자.
설비 {n}개를 한 번에 놓네. 건설 드론이 쉴 틈이 없겠어.
설계도에 설비가 {n}개나 있네.
한 번에 {n}개 놓을 자리를 잡았구나. 규모가 크네.
설계도를 펴니 지을 자리가 {n}개나 생겼어.
네 설계도에 든 설비가 {n}개야. 가방이 좀 가벼워지겠네.
설계도 한 장에 설비가 {n}개 들어가네.
방금 네가 놓은 설계도대로 지으면 설비 {n}개가 생기겠어.
건설 드론이 바빠지겠다. 설계도에 {n}개가 잡혔어.
네 설계도에 건설할 곳이 {n}개나 있네. 벨트 한 칸씩 센 거야.
#player.blueprint.done
계획한 설비 {n}개 다 지었네.
아까 놓은 설비 {n}개가 다 지어졌네.
설비 {n}개가 하나도 안 빠지고 다 지어졌네.
한꺼번에 계획한 설비 {n}개가 다 들어섰어.
아까 놓은 건물이 다 지어졌어. 잘 돌아가는지는 따로 봐야 해.
건설 계획에 있던 설비 {n}개가 완성됐어.
설비 {n}개 건설 끝났어. 수고했어.
설비 {n}개 다 지었네. 이제 잘 도는지 보면 되겠다.
네 설계도대로 {n}개를 다 지었네.
설계도 보고 짓던 설비 {n}개가 다 섰어.
네가 설계도로 놓은 {n}개가 마지막 하나까지 지어졌네.
아까 잡아 둔 자리 {n}개가 다 찼어.
설계도에 있던 {n}개는 이제 건설이 끝났어.
설계도에 있던 마지막 설비까지 다 지었어. 전부 {n}개야.
#player.removes.own
많이 치우니까 땅이 넓어 보이네.
설비 {n}개나 허무는 것도 일이지.
설비 {n}개 철거했네. 새로 지으려고?
> 새로 지을래 = 철거한 자리에 다시 지을 거구나.
> 그냥 비울래 = 빈 땅도 쓸모가 있지.
설비를 여러 개 치우는구나.
고치는 것보다 새로 짓는 게 빠를 때도 있지.
{n}개나 치우면 가방이 꽉 차겠는데.
설비를 철거하니 배치를 바꿀 자리가 생겼네.
네가 순식간에 설비를 {n}개나 철거했네.
설비 {n}개나 치웠네. 속 시원하겠다.
네가 설비를 {n}개 치웠네. 자리 다시 잡기 좋겠어.
설비 {n}개가 빠지니까 땅이 좀 보이네.
설비를 {n}개 거둬 갔구나. 가방에 자리가 꽤 필요했겠어.
네 설비를 {n}개 걷어 냈네.
공장에서 설비 {n}개를 철거했네.
네 쪽에서 걷어 낸 설비가 {n}개나 돼.
#player.removes.mine
어, 내가 지은 {what} 없어졌네.
네가 {what} 철거한 거 봤어.
내가 지은 {what} 치웠네. 그 자리 비워 둘까?
> 비워 둬 [keep] = 알았어. {what} 자리는 복구하지 않을게.
> 도로 놔 줘 [restore] = {what} 원래 자리에 놓아 볼게.
내가 지은 {what} 치웠구나. 괜찮아.
{what} 있던 자리에 뭐 지을 거야?
> 내가 쓸게 [keep] = 그래. {what} 자리는 비워 둘게.
> 원래대로 해 [restore] = 응. 철거한 {what:을} 다시 지어 볼게.
내가 지은 것도 필요하면 치워도 돼.
치운 {what:은} 다른 데 쓰면 되지.
네가 {what:을} 철거해서 자리가 좀 생겼네.
{what} 있던 자리가 비었네. 다시 지을까?
> 그대로 둬 [keep] = 알았어. {what} 있던 자리는 그대로 둘게.
> 다시 지어 [restore] = 응. {what:을} 다시 놓아 볼게.
내가 세워 둔 {what:을} 걷었구나.
내가 놓은 {what} 자리가 비었네.
내가 세운 {what:이} 철거됐네. 자리가 좀 났겠어.
내 {what:이} 있던 자리를 비웠네.
내가 놨던 {what:을} 거뒀네. 땅이 좀 필요했나 봐.
내 쪽 {what:을} 치운 거 봤어.
#player.removes.many
내가 지은 걸 많이 치웠네. 새로 지을 게 있나 봐.
내가 지은 것 중에 {n}개가 없어졌어.
내 건물 {n}개가 없어졌어. 다시 지을까?
> 비워 놔 [keep] = 알았어. 철거한 자리는 비워 둘게.
> 복구해 줘 [restore] = 철거한 설비를 다시 지어 볼게.
내 건물 {n}개 치웠네. 자리가 필요했어?
> 이대로 둘래 [keep] = 철거한 설비는 복구하지 않을게.
> 도로 지어 줘 [restore] = 그럼 빠진 설비를 다시 지어 볼게.
내가 지은 것도 걸리적거리면 치워도 돼.
내 건물을 {n}개나 치웠네. 그 자리에 뭐가 들어올지 궁금하다.
내 설비를 한꺼번에 치웠네. 가방이 금방 차겠어.
내 건물 {n}개를 치웠네. 괜찮아, 다른 데 지으면 돼.
네가 방금 철거한 설비 중에 내가 놓은 게 {n}개네.
내 설비를 한꺼번에 꽤 많이 걷었네.
내가 지은 게 여러 개 빠졌네. 자리 바꿀 생각인가 봐.
내가 놓은 설비를 여럿 치웠구나.
내 설비를 연달아 철거했네. 비워 둘 땅이 많나 봐.
내가 지은 걸 여러 개 걷어 냈네.
내가 쓰던 설비가 한꺼번에 많이 빠졌어.
#repair.start
{what} 근처에 빠진 설비를 다시 짓고 있어. 그대로 진행할까?
> 그냥 비워 둬 [keep] = 알았어. 빠진 설비는 다시 짓지 않을게.
> 다시 채워 줘 [restore] = 응. 빠진 설비를 원래 자리에 다시 놓아 볼게.
{what} 근처에 빠진 설비를 다시 놓으려고 해.
{what} 주변을 원래 배치대로 복구하는 중이야.
{what} 근처에 빈자리가 생겨서 수리를 시작했어.
{what} 쪽에 빠진 설비가 있더라. 고쳐 볼게.
{what} 쪽에 없어진 설비를 다시 놓기 시작했어.
{what} 근처에 빈자리가 생겨서 복구하는 중이야.
#repair.yield
{what} 근처는 다시 짓지 않고 네가 쓸 수 있게 둘게.
{what} 근처에 빠진 설비는 복구하지 않을게.
{what} 근처는 복구하지 않을게. 벨트가 끊긴 채 남을 수도 있어.
{what} 근처는 복구를 그만뒀어. 원래 배치와 달라질 거야.
{what} 근처는 다시 안 지을게. 생산량이 줄 수도 있어.
{what} 쪽 복구를 멈췄어. 빈자리는 네가 써도 돼.
#link.lost
{item} 만들던 공장이 없어져서 다시 지을 준비를 시작했어.
{item} 생산 설비가 없어졌어. 다시 지을 자리부터 찾아볼게.
{item} 만들 곳이 필요해서 다시 공사를 준비하고 있어.
없어진 {item} 공장을 대신할 설비를 준비 중이야.
{item} 생산 설비를 잃어서 새로 지을 계획을 잡았어.
{item} 만들던 곳이 없어졌네. 다시 지을 수 있을지 볼게.
없어진 {item} 공장 대신 새로 지을 곳을 찾고 있어.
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
네가 놓은 {what:이} 원래 배치에 딱 맞아.
네가 {what:을} 먼저 고쳤네. 덕분에 편해.
네가 {what:을} 놓아 줘서 수리에 쓸 재료를 아꼈어.
네가 놓은 {what:을} 쓸게. 설정도 맞는지 궁금하네.
#repair.done
{what} 쪽은 수리를 끝냈어.
{what} 근처는 수리했어. 제대로 돌아가는지는 아직 몰라.
{what} 근처에 빠졌던 설비는 내가 다시 놨어.
{what} 근처 수리가 끝났어. 이제 재료가 잘 들어오면 좋겠네.
{what} 근처를 고쳤어. 같은 곳을 또 고칠 일은 없으면 좋겠다.
{what} 근처 수리를 마쳤어. 생산이 재개됐는지는 아직 몰라.
{what} 쪽에 빠져 있던 설비를 다시 채웠어.
#player.upgrades.mine
내 설비가 {what:으로} 바뀌었네. 고마워.
내 설비를 {what:으로} 업그레이드했네. 잘 쓸게.
내가 놓은 설비 중 {n}개가 업그레이드됐네.
내 설비를 {what:으로} 업그레이드한 거 봤어.
네가 {what:으로} 바꿔 줬네. 잘 쓸게.
업그레이드한 {what:을} 반영해서 공장 배치를 다시 기록했어.
내가 지은 것까지 챙겨 줬네. {what} 잘 쓸게.
내 설비를 {what:으로} 바꿨구나. 새 설비가 더 빠르겠네.
내가 놓은 설비를 {what:으로} 바꿨네.
내 설비 하나가 {what:으로} 바뀌었네.
내가 쓰던 설비를 {what:으로} 업그레이드했구나.
내가 지은 설비를 손봤네. 이제 {what:이야}.
#player.changes.mine
내가 쓰던 {what} 주변이 달라졌네. 네가 쓰던 대로 둘게.
{what} 쪽을 손봤네. 그쪽은 이제 네가 맡는 걸로 알게.
{what} 쪽이 달라졌네. 이제 내가 관리할 설비에서 뺐어.
{what} 쪽은 네가 바꾼 대로 둘게. 생산량이 달라질 수도 있어.
{what:은} 이제 네가 쓰는 걸로 알고 있을게.
내가 쓰던 {what} 쪽을 바꿨네. 그대로 둘게.
{what} 근처가 바뀐 건 확인했어.
내 {what} 쪽이 달라졌네. 예전대로 되돌리진 않을게.
{what:은} 네가 바꾼 대로 둘게.
#player.changes.one
네가 제조법을 바꾼 {what:은} 네가 써. 나머지는 내가 볼게.
제조법을 바꾼 {what:은} 네 걸로 칠게.
제조법이 바뀐 설비는 네가 쓰고, 나머지는 내가 계속 돌릴게.
제조법이 달라진 {what:은} 내 생산량에서 뺐어.
네가 바꾼 {what} 제조법은 그대로 둘게.
만드는 물건이 바뀌었네. {what:은} 네가 쓰는 걸로 알게.
제조법이 바뀐 기계 {n}대는 빼고 내 생산량을 다시 계산했어.
내가 놓은 {what} 쪽에 제조법이 바뀐 설비가 있네.
제조법이 달라진 {what:은} 이제 네 몫으로 남겼어.
네가 제조법을 고친 {what:은} 내 공장 계산에서 뺐어.
{what} 제조법을 바꾼 곳은 네가 맡는 걸로 계산했어.
#work
방금 {what} 설치했어.
방금 {what} 지었어. 거기서 보여?
> 잘 보여 = 그럼 멀리서도 찾기 쉽겠네.
> 잘 안 보여 = 내가 놓은 {what:은} 멀리선 잘 안 보이나 봐.
공장에 {what} 붙였어.
{what} 지었더니 빈 땅이 또 줄었네.
이번엔 {what} 지었어.
{what} 놓으니까 이제 좀 공장 같네.
{what} 세웠어. 네가 써도 돼.
공장에 {what} {n}개 더 설치했어.
{what} 설치했어. 준비하는 데 시간이 더 걸리네.
#work.power
{what} 하나 더 세웠어.
{what:은} 방금 설치했어.
{what} 놓느라 땅을 좀 썼어.
{what} 세웠어. 전력망에 잘 이어졌는지 봐야지.
{what} 근처에 뭐 지을 거 있어?
> 기계 몇 대 = 전기가 가까우니 편하겠네.
> 비워 둘래 = 그래. 비어 있어도 괜찮지.
{what} 설치했어. 전기가 충분한지는 아직 모르겠어.
{what} 설치했어. 전력망에서 공급량과 소비량을 비교해 봐.
지금 세운 {what}, 그쪽에선 잘 보여?
> 보이네 = 거기서도 내가 세운 {what:이} 보이는구나.
> 잘 안 보여 = 내가 놓은 {what:은} 가까이서 한번 봐.
전력 설비를 좀 늘렸어. 이번엔 {what:이야}.
내가 {what:을} 하나 더 세웠어.
#work.belt
벨트 좀 깔았어.
{what:으로} 길 하나 이었어.
벨트 깔았어. 물건이 지날 길을 내는 중이야.
내 벨트가 길을 막으면 위로 넘겨서 지어도 돼.
벨트는 놓아도 놓아도 모자라네.
벨트 깔았어. 이제 들고 나를 일이 줄겠다.
벨트 깔았어. 아직 물건이 지나가는지는 몰라.
{what} 깔았어. 물건이 움직이면 벨트 방향이 더 잘 보이겠네.
{what} 깔았어. 물건이 얼마나 지나갈지는 아직 몰라.
벨트 이었어. 이제 물건이 잘 오는지 보면 돼.
#work.sorter
분류기 달았어. 방향은 안 틀렸겠지.
{what} 방금 달았어.
분류기 붙였어. 전기가 와야 움직이겠네.
분류기 다니까 손으로 넣을 일이 줄겠어.
{what} 달았어. 딱 닿는 거리네.
분류기 달았어. 움직이려면 전기가 필요해.
{what:은} 볼수록 작네.
분류기 하나 달았어. 나보단 부지런하겠지.
분류기는 달고 돌아서면 잘 안 보여.
{what} 달았어. 물건이 쌓이면 분류기 속도도 확인해 봐.
{what} 달았어. 옮길 거리가 멀수록 시간도 더 걸려.
{what} 달았어. 물건을 놓을 자리가 꽉 차면 멈출 거야.
#work.smelter
{what} 하나 세웠어.
{what} 놨어. 원료도 맞춰서 넣어야지.
{what} 놨어. 원료를 가공할 자리야.
제련기가 늘어서 자리가 꽤 차네.
{what} 세웠어. 제련한 걸 빼낼 자리도 필요해.
{what} 놓으니까 공장 느낌 나네.
{what:은} 전기를 꽤 먹어. 전력도 봐야겠다.
내가 새로 놓은 제련기야. 이제 광석을 녹일 자리가 늘었네.
{what} 지었어. 원료를 나를 벨트까지 놓으려면 땅이 꽤 필요하네.
{what} 지었어. 옆에서 바로 가공하면 덜 옮겨도 되겠네.
#work.assembler
{what} 세웠어. 손으로 하던 일을 덜 수 있겠네.
{what} 놨어. 손으로 만들 일이 좀 줄겠지.
{what} 자리 잡느라 땅 좀 썼어.
공장에 {what} 놨어. 네가 써도 돼.
{what} 설치했어. 재료가 다 들어와야 돌아가.
방금 놓은 {what} 근처에 더 지을 생각이야?
> 더 늘릴 거야 = 옆에 더 붙이면 보기 좋겠네.
> 충분해 = 그래. 이 정도면 되겠지.
{what} 놨어. 재료 넣을 분류기도 달아야지.
{what} 세웠어. 다 만든 거 빼낼 벨트도 있어야지.
{what} 설치했어. 돌리려면 전기가 필요해.
{what} 세웠어. 재료 종류가 많으면 벨트 배치도 복잡해지겠네.
방금 놓은 {what} 옆에 뭐 더 지을 거야?
> 벨트 놓을 거야 = 기계 옆으로 벨트를 지나가게 할 거구나.
> 비워 둘래 = 기계 옆을 비워 두면 나중에 쓰기 편하겠네.
#work.chem
{what} 지었어. 재료가 꽤 들어가겠네.
{what} 옆에는 저장 탱크가 있으면 편하지.
{what} 지었어. 재료마다 벨트를 나누면 덜 헷갈리겠네.
공장에 {what} 설치를 마쳤어.
{what} 세웠어. 전기도 제법 들겠네.
{what} 놓고 보니 덩치가 꽤 커.
{what} 옆에 뭐 지을 생각 있어?
> 저장 탱크 하나 = 남는 걸 모아 두기 좋겠네.
> 아직 없어 = 그래. 천천히 생각해.
{what} 놨어. 냄새는 안 나네. 다행이야.
내가 지은 {what:은} 모양만 봐도 알겠어?
> 바로 알겠어 = 화학 설비가 눈에 익었나 보네.
> 이름 보고 알았어 = 나도 헷갈릴 땐 설비 이름부터 봐.
#work.lab
매트릭스 연구소를 지었어.
연구소는 높아서 멀리서도 찾기 쉬워.
연구소 세웠어. 벨트로 큐브를 옮기면 한결 편하겠네.
연구소 지었어. 전기가 좀 들겠네.
큐브 중에 무슨 색이 제일 좋아?
> 파란색 = 제일 먼저 만드는 색이네.
> 보라색 = 만들기 까다로운 색인데.
> 전부 다 = 여러 색이 같이 있는 게 좋구나.
연구소 지었어. 안에 들어가 볼 순 없지만.
연구소 한 층 올렸어.
연구소를 지었어. 큐브를 만들 수도 있고 연구에 쓸 수도 있어.
{what} 세웠어. 연구가 얼마나 진행됐는지 궁금하네.
연구소 지었어. 넌 연구소를 위로 쌓는 편이야?
> 위로 쌓아 = 연구소를 쌓으면 땅을 아낄 수 있지.
> 옆으로 늘려 = 옆으로 늘리면 연구소가 한눈에 보이겠네.
#work.station
{what} 세웠어. 멀리서도 보이겠네.
{what} 놓느라 땅을 좀 넓게 썼어.
{what} 지었어. 날아서 옮기면 길은 따로 안 깔아도 되지.
{what} 세우고 보니 내가 참 작다.
{what} 지었어. 화물 드론을 쓰려면 전기가 필요해.
{what} 설치했어. 어떤 물건을 주고받을지는 설정에 달렸어.
{what} 세웠어. 충전될 때까지는 좀 기다려야 해.
{what:은} 전기를 많이 먹어. 그래도 들고 나르는 것보단 낫지.
#work.turret
{what:을} 세웠어. 쓸 일은 없으면 좋겠다.
포탑 하나 놨어. 혹시 모르니까.
{what} 놨어. 사정거리 안에 있는 공장을 지키려고.
공장 지키려고 {what} 지었어.
{what} 세웠어. 옆에 더 놓을 생각 있어?
> 몇 대 더 = 많을수록 든든하지.
> 여기까지만 = 그래. 포탑은 지금 있는 만큼으로 충분하구나.
포탑 세우니까 조금 든든하네.
{what:이} 있으니 일할 때 마음이 좀 놓이네.
{what} 세웠어. 넌 포탑을 모아 놓는 편이야?
> 모아 놓지 = 포탑을 모으면 한곳을 지키기 좋겠네.
> 띄워 놓지 = 포탑을 띄워 놓으면 더 넓게 지킬 수 있겠네.
#work.storage
{what} 하나 놨어. 너도 써도 돼.
물건 넣어 둘 {what} 지었어.
{what} 지었어. 위에 더 쌓을 생각 있어?
> 위로 쌓을래 = 그럼 땅을 아끼겠네.
> 하나면 돼 = 그래. 모자라면 그때 쌓지 뭐.
{what} 놨어. 가방에 다 안 들어가는 짐도 맡길 수 있겠네.
{what} 놨어. 이제 벨트를 이어야지.
{what:이} 생겼으니 짐을 나눠 둘 수 있겠네.
내가 {what:을} 놨어. 물건 쌓아 둘 자리가 생겼어.
{what} 설치했어. 얼마나 들어갈지 궁금하네.
{what} 설치했어. 쓰고 남는 건 여기에 모아 둬도 돼.
{what} 지었어. 넌 보통 가득 채워 둬?
> 넉넉히 쌓아 = 넉넉히 모아 두면 생산이 멈춰도 한동안 쓸 수 있지.
> 쓸 만큼만 둬 = 그럼 남는 물건을 더 넣을 자리도 있겠네.
#work.miner
원료를 구하려고 {what} 놨어.
{what} 자리 잡느라 땅 모양을 한참 봤어.
{what} 지었어. 나오는 걸 나를 벨트도 놔야지.
원료 모으는 건 기계에 맡기려고 {what} 놨어.
{what} 놨어. 전기가 닿는지 봐야지.
{what} 놨어. 원료는 보통 어떻게 구해?
> 직접 캐 = 직접 캐면 당장 쓸 만큼만 챙기긴 편하지.
> 기계로 캐 = 기계로 캐면 자리를 비워도 되겠네.
{what} 세웠어. 얼마나 나오는지는 좀 봐야지.
{what} 놓고 보니 공장이 더 시끄러워질 것 같네.
{what} 놓았어. 많이 나올수록 빨리 옮겨야겠네.
{what} 지었어. 넌 원료를 어디서 써?
> 나온 데서 바로 = 원료를 멀리 옮길 일이 줄겠네.
> 공장에 모아서 = 한곳에 모으면 원료가 얼마나 남았는지 보기 편하겠네.
#work.launcher
발사 준비로 {what} 세웠어.
{what} 세웠어. 발사할 물건을 실어 오는 게 또 일이네.
{what} 지었어. 발사까지는 준비할 게 많지.
{what} 놓고 나니 자꾸 하늘을 보게 되네.
{what:은} 전기를 꽤 먹어. 발전소도 봐야겠다.
{what} 지었어. 거기서도 보여?
> 잘 보여 = 크긴 하지.
> 안 보여 = 가까이 오면 보일 거야.
{what} 세웠어. 발사하는 모습도 볼 수 있으면 좋겠네.
{what:으로} 쏘는 거, 은근히 기다려지네.
{what} 지었어. 발사할 물건을 여기까지 나르는 게 더 큰일일지도 몰라.
{what} 세웠어. 발사할 때 어디서 보는 게 좋아?
> 바로 옆에서 = 가까이서 보면 발사 순간이 잘 보이겠네.
> 멀리서 봐 = 멀리선 어느 쪽으로 쏘는지 한눈에 보이겠네.
#work.other
이번엔 공장에 {what} 지었어.
방금 {what} 세웠어.
{what} 지어 놨어. 필요하면 써.
{what} 놓으니 풍경이 좀 달라졌네.
{what:은} 너도 써도 돼.
{what} 지었어. 나중에 옮길 일 없으면 좋겠다.
{what:은} 놓기 전보다 놓은 뒤에 더 커 보이네.
{what} 설치를 마쳤어. 다음에 쓸 자리는 남았으면 좋겠네.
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
내가 {item:을} 손으로 만들고 있어. 잠깐 얘기할까?
> 얼마나 걸려 = {item:은} 손으로 만드는 중이라 좀 걸려.
> 조용히 해 줘 [quiet] = 응. 말을 줄일게.
{item} 만드는 법은 이제 외웠어.
직접 만들면 재료가 얼마나 드는지 실감이 나.
{item} 만드는 동안에도 동료 창은 열 수 있어.
제작 목록 맨 앞은 {item:이야}.
{item} 만드는 중이야. 이럴 땐 손이 몇 개 더 있으면 좋겠네.
#work.gather
{item} 좀 모으고 있어.
{item} 찾으러 나왔어.
{item:은} 직접 모으는 중이야.
{item:은} 이번에 직접 구하러 나왔어.
먼저 {item}부터 구하고 있어.
재료 찾으러 다니다 보니 길을 다 외우겠어.
이번에 챙길 건 {item:이야}.
지금은 {item} 모으는 게 먼저야.
직접 모으다 보면 채굴기가 그리워져.
{item} 좀 챙겨서 돌아갈게.
{item} 때문에 발품 좀 파는 중이야.
{item} 구하는 동안엔 내가 채굴기야.
#work.fuel
내 연료가 바닥나기 전에 좀 채워야겠어.
연료부터 채울게. 중간에 서면 곤란하니까.
내 연료부터 채우고 있어.
움직이려면 연료가 있어야지. 좀 채울게.
내 연료를 채우는 중이야.
나도 연료가 있어야 움직여. 너랑 똑같아.
내 연료부터 보충하려고 해.
내 연료를 보충하고 있어. 멀리 가려면 미리 챙겨 둬야지.
#work.walk
좀 머네. 걸어가는 중이야.
이 행성, 생각보다 넓네.
왔다 갔다 하는 게 일이네.
한참 걸었는데 아직도 가는 중이야.
가는 길이 머니까 생각할 시간은 많네.
이러다 {planet} 한 바퀴 돌겠네.
이 길에 벨트를 깔면 꽤 많이 들겠어.
오래 걸어도 이젠 좀 익숙해.
멀리 걸을 땐 다리가 두 개 더 있으면 좋겠네.
걷다 보면 공장 지을 자리가 눈에 띄네.
이렇게 멀면 그냥 날아가고 싶어지네.
걷다 보면 행성이 둥글다는 게 실감 나.
한참 걷고 있어. 내 다리도 공장만큼 바쁘네.
한참 걸었더니 다음 공장은 좀 더 가까이 짓고 싶네.
#work.stuck
내 작업이 6분째야. 아직 좀 더 걸리겠네.
같은 작업을 6분 넘게 하고 있어.
내가 맡은 작업이 6분이 지나도 안 끝나네.
내 작업이 벌써 6분을 넘겼어. 평소보다 길게 느껴지네.
내가 같은 작업을 붙든 지 6분이 넘었어.
작업이 길어지네. 6분 동안 새로 지은 설비가 없어.
지난 6분 동안 내가 새로 지은 설비가 없어.
6분째 작업 중이야. 아직 끝이 안 보이네.
같은 작업을 시작한 지 벌써 6분이 지났어.
#work.done
그동안 설비 {n}개 지었어. 작은 것까지 다 세서.
> 내 것도 도와줘 [build] = 네 건설 계획도 살펴볼게.
건물 {n}개 지었어. 손이 꽤 갔네.
건물을 {n}개나 지었는데 말로 하니까 별거 아닌 것 같네.
건물 {n}개 더 지었어. 보러 올래?
> 위치 알려 줘 [mark] = 내가 있는 곳을 화면에 표시했어.
> 괜찮아 = 그래. 나중에 봐.
건물 {n}개 더 지었어. 너도 같이 써.
설비를 {n}개 더 지었어. 손가락으론 다 못 세겠네.
벨트도 설비로 쳐서 {n}개를 더 지었어.
#fly.first
지금 {planet:으로} 가는 길이야.
{planet:으로} 갈게. 걸어갈 순 없으니까.
우주로 나왔어. {planet}까진 좀 멀어.
{planet}까진 날아가야 해.
목적지는 {planet:이야}. 다녀올게.
{planet} 가는 길, 잘 봐 둬야지.
{planet:으로} 가려니 연료가 신경 쓰이네.
{planet} 가는 길에 별 좀 보겠네.
{planet:으로} 출발했어. 가는 동안에도 무전은 돼.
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
{planet:으로} 가는 중이야. 내 위치를 표시할까?
> 표시해 [mark] = 내 위치 표시를 켜 뒀어.
> 됐어 = 응. 위치 표시 없이 갈게.
{planet}에 다녀올게. 비행 중에도 동료 창은 열려.
#fly.space
우주는 조용하네.
별은 많은데 볼 건 없어.
{planet} 가는 길이 생각보다 머네.
날아가는 김에 별 구경 중이야.
아직 날아가는 중이야. 행성 사이가 넓긴 하네.
멀리 있어도 네 말은 잘 들려.
{planet}까지 가는 데 꽤 오래 걸리네.
{planet}에 가려고 출발한 지 1분 반이 넘었네.
아직 {planet} 가는 중이야. 우주에선 할 일이 별로 없네.
#fly.land
{planet} 도착했어.
착륙했어. {planet:이야}.
{planet}까지 왔어. 연료 쓴 보람이 있네.
{planet}에 왔어. 이제 좀 쉬어 가고 싶네.
{planet} 오는 길은 이제 알겠어.
{planet:은} 직접 와서 보니 또 다르네.
{planet} 도착. 꽤 오래 날았네.
{planet}에 도착했어. 무전도 잘 돼.
{planet}에 내렸어. 위에서 볼 때랑은 느낌이 다르네.
{planet}에 발 디뎠어.
지금 내가 있는 행성은 {planet:이야}.
{planet}에 내려왔어. 비행은 잠깐 끝이네.
내가 내린 곳은 {planet:이야}.
#fly.home
{planet}에 다시 도착했어.
{planet}에 돌아왔어. 별일 없었지?
> 그대로야 = 공장은 그대로구나. 다행이네.
> 바빴어 = 바빴구나. 난 이제 비행을 마쳤어.
{planet}에 복귀했어. 길이 익숙하네.
{planet:으로} 돌아왔어.
다녀오니까 역시 {planet:이} 편하네.
돌아오는 비행을 마쳤어. 지금은 {planet:이야}.
돌아오는 길에 {planet} 생각이 나더라.
{planet}에 돌아왔어. 무슨 일 있었어?
> 좀 지었어 = 내가 없는 동안 설비를 더 지었구나.
> 별일 없었어 = 비행하는 동안 별일 없었다니 다행이네.
#along.accept
동행 신청 받았어. 지금 일을 멈출 수 있는지 볼게.
네가 내린 곳으로 갈 수 있나 볼게.
같이 다니자는 부탁은 받았어. 아직 출발하진 않았어.
네가 있는 행성까지 날 수 있는지 드라이브 엔진부터 봐야겠네.
네가 있는 행성으로 가기 전에 돌아올 연료까지 계산해 볼게.
같이 가자는 얘긴 들었어. 지금 출발할 수 있을지 볼게.
동행 요청은 받아 뒀어. 움직일 수 있는지 먼저 봐야 해.
#along.wait
네가 행성에 착륙할 때까지 출발을 미룰게.
네가 땅에 내려야 내가 합류할 수 있어.
네 착륙을 기다리고 있어. 동행을 취소할까?
> 일단 취소 [work] = 응. 이번 동행 신청은 취소했어.
네 착륙을 기다리는 중이야. 너무 오래 걸리면 동행은 취소돼.
가스 행성엔 착륙할 수 없어. 땅에 내릴 때까지 기다릴게.
네가 아직 비행 중이라 동행은 대기 중이야.
네가 땅에 내려야 내가 갈 행성이 정해져.
#along.busy
먼저 맡은 일이 남아서 네가 있는 행성으로 아직 못 떠났어.
하던 일이 끝나면 네가 있는 행성으로 갈 수 있나 볼게.
지금은 일을 멈출 수 없어. 먼저 가 있어도 돼.
하던 일이 길어지면 이번엔 같이 못 갈 수도 있어.
아직 일이 남았어. 나 기다리느라 네 일까지 미룰 필요는 없어.
바로 합류하긴 어려워. 일이 10분 넘게 더 걸리면 동행은 취소돼.
#along.limit
하던 일이 길어져서 같이 가기로 한 건 취소했어.
10분 동안 일을 멈출 수 없어서 합류를 취소했어.
> 알았어 = 응. 이번엔 따로 다닐게.
먼저 맡은 일 때문에 못 가게 됐어. 나 기다리지 마.
하던 일이 길어져서 이번 동행은 취소됐어.
같이 가기로 한 건 취소했어. 난 하던 일부터 마저 할게.
하던 일이 늦어져서 못 갔네. 같이 가려면 내 일이 끝난 뒤가 좋겠어.
#along.timeout
20분 동안 출발을 못 해서 이번 동행은 취소했어.
기다리다 동행이 취소됐어. 다음엔 20분 안에 출발해야 해.
출발할 시간이 지나서 같이 갈 수 없게 됐어.
기다리다 시간이 다 돼서 못 떠났어. 난 아직 {planet}에 있어.
오래 기다려도 출발을 못 했어. 이번엔 나 없이 먼저 가.
동행 신청을 받고 20분이 지나서 출발을 취소했어.
#along.stop
네가 있는 행성으로 떠나기 전에 동행을 취소했어.
같이 가려던 건 취소했어. 날 기다리지 않아도 돼.
이번 동행 신청은 취소했어. 다음에 다시 신청할 수 있어.
동행은 취소했어. 지금은 네가 다른 행성으로 가도 따라가지 않아.
동행을 취소했어. 난 아직 {planet}에 있어.
이번 동행은 취소했어. 비행에 쓸 연료는 아꼈네.
#along.go
네가 있는 행성으로 출발했어. 원래 하던 일은 잠시 미뤘어.
같이 다니려고 네가 내린 행성으로 출발했어.
네가 내린 행성으로 가는 중이야. 도착하면 네 뒤를 따라갈게.
네가 있는 행성으로 가고 있어. 돌아갈 때 쓸 연료도 신경 쓰이네.
네가 착륙한 행성으로 나도 출발했어.
네가 있는 행성으로 날아가고 있어. 다른 행성으로 가면 엇갈릴 수 있어.
#along.here
네가 있는 행성에 내렸어. 이제 뒤따라갈게.
> 돌아가도 돼 [home] = 그럼 원래 있던 행성으로 돌아갈 준비할게.
나도 네가 있는 행성에 내렸어. 네 뒤를 따라갈게.
> 이제 돌아가 [home] = 알았어. 돌아갈 연료부터 확인해야겠네.
나도 착륙했어. 가방에 필요한 물건 있어?
> 가방 보자 [trade] = 응. 두 가방에 뭐가 있는지 보자.
> 돌아가도 돼 [home] = 응. 같이 걷는 건 여기까지 하고 돌아갈게.
네가 있는 행성에 도착했어. 돌아가라고 하면 언제든 준비할게.
> 이만 돌아가 [home] = 응. 원래 있던 행성으로 돌아갈게.
네가 있는 행성에 내렸어. 한곳에 오래 머물면 난 먼저 돌아갈게.
착륙했어. 이제 같이 다니면 되겠네.
#along.chat
한동안 멈춰 있네. 난 먼저 돌아갈까?
> 돌아가도 돼 [home] = 응. 난 먼저 돌아갈 준비할게.
> 더 있자 = 그래. 자동 복귀할 때까진 같이 있을게.
잠깐 쉬는 중이구나. 난 먼저 돌아갈까?
> 먼저 돌아가 [home] = 그럼 원래 있던 행성으로 돌아갈게.
한동안 같은 자리에 있네. 동행은 이쯤에서 끝낼까?
> 돌아가도 돼 [home] = 그럼 같이 걷는 건 여기까지 하고 돌아갈게.
한동안 같이 멈춰 있으면 난 원래 일하던 행성으로 돌아가게 돼.
> 지금 돌아가 [home] = 응. 지금부터 돌아갈 준비할게.
네가 멈춘 지 좀 됐네. 난 돌아가도 될까?
> 이제 됐어 [home] = 알았어. 난 돌아갈 준비할게.
네가 가만히 있으니 나도 하늘 구경할 틈이 생기네.
#along.idle
네가 한동안 멈춰 있길래 난 이제 돌아가려고 해.
같은 자리에 머문 지 10분이 됐네. 난 원래 있던 행성으로 돌아갈게.
한참 멈춰 있었네. 돌아갈 연료가 충분한지 봐야겠어.
오래 쉬었네. 난 먼저 돌아갈 준비를 할게.
오래 멈춰 있길래 난 먼저 복귀하려고 해.
같은 자리에 오래 있었네. 난 공장 일하러 돌아갈 준비를 할게.
#along.return
원래 있던 행성으로 돌아갈 준비를 시작했어.
돌아갈 준비 중이야. 연료가 충분한지 확인해야 해.
동행은 여기까지야. 돌아갈 준비할게.
돌아갈 준비 중이야. 비행할 수 있는지 먼저 봐야겠어.
돌아갈 준비 중이야. 연료가 부족하면 석탄이 필요할 수도 있어.
원래 있던 행성으로 돌아갈 준비 중이야. 공장 일은 그때까지 미뤄 둘게.
#along.back
원래 있던 행성으로 날아가는 중이야.
돌아가는 길이야. 공장 일은 도착할 때까지 미뤄 뒀어.
돌아가는 비행을 시작했어. 이제 네 뒤를 따라가진 않아.
원래 있던 행성으로 날아가고 있어. 가는 동안에도 무전은 돼.
돌아가는 중이야. 이번엔 연료가 끝까지 버텨 주면 좋겠네.
돌아가고 있어. 아직 비행 중이야.
#along.home
원래 있던 행성에 돌아왔어.
같이 다니던 건 끝났어. 원래 있던 행성에 내렸어.
동행을 마치고 원래 공장이 있는 행성에 돌아왔어.
원래 있던 행성에 돌아오니 풍경이 낯익네.
동행 끝내고 돌아왔어. 다시 익숙한 풍경이네.
원래 있던 행성으로 돌아왔어. 이번 동행은 끝이야.
#along.star
다른 항성계까진 따라갈 수 없어.
> 알았어 = 응. 합류는 같은 항성계 안에서만 가능해.
항성계 밖으로는 따라갈 수 없어.
같은 별을 도는 다른 행성까지는 따라갈 수 있어.
다른 항성계에선 네가 착륙해도 만나러 갈 수 없어.
항성계가 달라서 이번엔 같이 갈 수 없어.
같이 다니려면 같은 항성계에 있어야 해.
#along.empty
네가 있는 행성까지 갈 연료가 부족해서 출발을 취소했어.
비행할 에너지가 부족해서 이번 합류는 취소했어.
가방까지 봤는데 비행할 연료가 부족해.
돌아올 연료까지 다 써도 네가 있는 행성에는 못 가.
내 연료로는 네가 있는 행성까지 못 가. 이번엔 나 기다리지 마.
같이 가기엔 연료가 모자라서 이번 동행은 취소했어.
네가 있는 데까지 날아갈 연료를 못 구했어. 이번엔 못 가.
#along.thrust
지금은 행성 사이를 날 수 없어. 드라이브 엔진이 충분한지 봐야겠네.
행성 사이를 날아갈 경로를 정하지 못했어.
비행 계획을 못 세웠어. 드라이브 엔진 속도도 살펴봐야겠네.
비행 계획을 못 세웠어. 출발지와 목적지부터 다시 봐야겠네.
행성 간 비행을 시작하지 못했어. 나 기다리지 마.
이번엔 행성 사이를 날 수 없겠어. 드라이브 엔진 속도도 확인해야겠네.
행성 간 비행이 어렵네. 드라이브 엔진은 2단계 이상이어야 해.
#along.fuel
돌아갈 연료가 모자라. 석탄 기다리는 중이야.
돌아갈 연료가 부족해. 석탄은 10분까지만 기다릴게.
원래 있던 행성으로 돌아가려면 석탄이 더 필요해.
연료가 모자라서 돌아가지 못했어. 석탄이 없으면 시간이 더 걸리겠네.
공장에 돌아갈 연료가 부족해. 지금은 출발하기 어려워.
돌아갈 연료가 모이길 기다리고 있어.
복귀하려면 연료가 더 있어야 해. 아직은 못 떠나.
#along.limitfuel
석탄은 더 안 기다릴게. 돌아갈 에너지가 모이면 출발할 수 있어.
석탄을 기다리다 시간이 다 됐어. 복귀할 에너지가 모자라네.
석탄을 10분 기다렸어. 돌아갈 수 있는지 다시 볼게.
복귀할 연료가 빠듯해. 출발이 더 늦어질 수 있어.
석탄을 기다리는 시간은 끝났어. 돌아갈 수 있는지 다시 확인할게.
이제 석탄 대신 복귀에 쓸 에너지가 모이길 기다려야겠네.
#along.rest
우리 공장에 돌아왔어. 일은 멈춰 뒀어.
원래 공장으로 돌아왔어. 작업은 일시 정지 상태야.
우리 공장에 도착했어. 일은 잠시 멈출게.
우리 공장에 내려왔어. 지금은 쉬는 중이야.
원래 일하던 행성에 착륙했어. 일은 잠시 멈출게.
공장까지 돌아왔어. 일은 쉬었다가 할게.
#along.resume
다시 네 곁에서 같이 다닐게.
네 뒤를 다시 따라갈게. 먼저 가도 돼.
같이 다니는 걸 다시 시작했어.
동행을 이어 갈게. 나도 같은 행성에 있어.
동행 중이야. 이제 다시 움직일 수 있어.
아까 하던 대로 같이 다닐게.
#player.leaves
다녀와. 멀리 가도 무전은 돼.
> 같이 가자 [along] = 네가 행성에 내리면 나도 갈 수 있는지 볼게.
조심해서 가.
> 같이 가자 [along] = 먼저 내려. 나도 갈 수 있으면 따라갈게.
우주에서도 동료 창으로 내 소식을 볼 수 있어.
돌아올 연료는 꼭 챙겨.
{planet} 떠났구나. 어디로 가?
> 옆 행성 = 금방 다녀오겠네.
> 다른 별 = 멀리 가네. 난 여기 남아 있을게.
돌아오는 길도 잘 기억해 둬.
이제 너 보려면 하늘을 봐야겠다.
{planet}에서 출발했네. 나도 따라갈까?
> 같이 가자 [along] = 네가 내릴 곳에 갈 수 있는지 볼게.
> 혼자 갈게 = 응. 이번엔 혼자 다녀와.
{planet}에서 출발했네. 잘 다녀와.
우주에선 가까워 보이는 행성도 꽤 멀더라.
발밑에 있던 행성이 한눈에 들어오겠네.
잘 다녀와. 난 {planet}에서 일하는 중이야.
다녀와. 돌아올 때 쓸 연료도 챙기고.
#player.leaves.follow
같은 항성계 안에서만 합류할 수 있어.
{planet} 떠났구나. 나도 갈 수 있는 곳이면 좋겠네.
네가 어디 내리는지 알아야 나도 갈 수 있어.
멀리 가 있어도 동료 창은 열 수 있어.
따라가려면 연료부터 봐야겠네.
{planet}에서 출발했구나. 먼저 가 있어도 돼.
우주에선 만나기 어려워. 다른 행성에 내리면 합류가 가능할 수도 있어.
네가 땅에 내려야 나도 목적지를 알 수 있어.
#player.leaves.first
나가는구나. 돌아올 연료는 남겨 둬.
떠나는구나. 다녀와.
> 같이 가자 [along] = 네가 착륙하면 거기까지 갈 연료가 있는지 볼게.
{planet} 밖으로 나갔구나.
> 같이 가자 [along] = 네가 내리는 곳으로 갈 수 있는지 볼게.
우주에서 {planet} 보면 어떻게 보여?
> 작아 보여 = 걸어 다니면 한참인데.
> 아직 커 = 아직 가까운가 보네.
{planet} 떠나는 거 봤어.
어디부터 가 보려고?
> 가까운 행성 = 가까운 행성부터 둘러볼 거구나.
> 멀리 갈 거야 = 그럼 연료를 넉넉히 챙겨야지.
새 행성에 가면 무슨 광석이 있나부터 봐.
멀리 나가도 무전은 잘 들려.
#player.returns
벌써 왔네.
돌아왔구나.
잠깐 나갔다 왔구나.
밖은 어땠어?
> 조용했어 = 비행길이 조용했다니 다행이네.
> 복잡했어 = 고생했네. 좀 쉬어.
돌아오는 길은 괜찮았어?
> 금방 왔어 = 귀환이 빨랐구나.
> 연료가 빠듯해 = 얼른 채워. 다음엔 넉넉히 들고 가.
왔구나. 숨 좀 돌려.
멀리 갈 줄 알았는데 금방 왔네.
돌아왔다니 반갑네.
다시 돌아왔네. 길은 익숙했어?
> 익숙해 = 익숙한 길이라 돌아오기 편했겠네.
> 좀 낯설어 = 하늘에서 내려다보면 익숙한 곳도 낯설지.
금방 돌아왔네. 아직 인사한 지 얼마 안 됐는데.
떠났다가 돌아오는 데 십 분도 안 걸렸네.
떠났던 행성에 다시 내렸네. 금방 다녀왔구나.
금방 돌아왔네. 짧은 비행이었나 봐.
출발한 지 얼마 안 돼서 돌아왔네.
네가 떠났던 행성에 벌써 돌아왔어.
다녀왔네. 오래 걸리진 않았구나.
잠깐 나갔다가 돌아왔네. 착륙한 거 봤어.
#player.returns.long
한참 만이네. 잘 다녀왔어?
> 잘 다녀왔어 = 먼 길이었을 텐데 다행이네.
> 좀 힘들었어 = 고생했어. 이제 좀 쉬어.
떠났던 행성에 오랜만에 돌아왔네.
오래 나갔다 왔네. 어디가 제일 괜찮았어?
> 다른 행성 = 다른 행성이 더 좋았구나. 나도 궁금하네.
> 여기가 나아 = 그래. 있던 데가 편하지.
돌아왔네. 내 위치도 볼래?
> 표시해 줘 [mark] = 네 화면에 내 위치를 찍었어.
> 괜찮아 = 그래. 곧 보겠지.
왔구나. 오래 걸렸네.
돌아왔구나. 한동안 떨어져 있었네.
오래 비웠네. 공장부터 한번 둘러봐.
한참 안 보여서 어디 눌러앉은 줄 알았어.
한참 비웠다가 다시 같은 행성에 왔구나.
오래 다녀왔네. 돌아온 건 확인했어.
떠났던 행성에 돌아올 때까지 십 분은 걸렸네.
오랜만에 네가 착륙했네. 잘 다녀왔어?
> 잘 다녀왔어 = 먼 길 다녀오느라 고생했네.
> 다음 일 보자 [goal] = 돌아온 김에 동료 창에서 다음 목표를 정할 수 있어.
#player.arrives.factory
{planet}에 도착했네. 건물이 보이는데 나도 갈까?
> 같이 가자 [along] = {planet}까지 날아갈 수 있는지 볼게.
{planet}에 벌써 건물이 있네. 내 도움이 필요해?
> 이리 와 [along] = 응. 네가 있는 행성까지 갈 연료가 충분한지 볼게.
{planet}에 뭐가 지어져 있는지 궁금하네. 같이 볼까?
> 같이 가자 [along] = 응. 그 행성에 나도 갈 수 있는지 확인할게.
{planet}에 내렸구나. 이미 지어 놓은 게 있네.
네가 도착한 곳이 {planet:이구나}. 설비가 좀 있던데.
{planet}에 착륙했네. 빈 땅만 있는 곳은 아니구나.
{planet}엔 먼저 지은 건물이 있네. 같이 갈까?
> 이리 와 [along] = {planet}까지 갈 수 있을지 볼게.
> 혼자 볼게 [later] = 그럼 {planet}에 가는 건 미룰게.
#player.arrives
{planet}에 도착했네. 아직 지어 놓은 건물이 없어.
{planet}엔 건물이 없네. 나도 가서 같이 다닐까?
> 같이 가자 [along] = {planet}까지 갈 연료가 충분한지 볼게.
{planet}에 공장을 지으면 뭐부터 놓을 거야?
> 발전기 = 그래. 전기가 먼저지.
> 채굴기 = 캐려면 전기도 필요할 텐데.
> 구경만 할래 = 그래. 둘러보다 와.
{planet} 풍경이 궁금하네. 같이 구경할까?
> 같이 가자 [along] = 응. 나도 {planet}까지 갈 수 있는지 볼게.
> 혼자 볼게 = 응. 혼자 천천히 둘러봐.
{planet}엔 공장이 없어서 조용하겠네.
{planet}에선 아직 벨트 밟을 일이 없겠어.
{planet}에 공장을 지으면 기존 건물과 겹칠 걱정은 없겠네.
{planet}엔 이정표로 삼을 화물 정거장도 없네.
{planet}에 내렸네. 무슨 광석이 있나 봐 둬.
{planet:은} 어때? 지을 만한 땅이 있어?
> 넓어 = 그럼 나중에 쓸 데가 있겠네.
> 별로 없어 = 그럼 광석만 캐 와야겠네.
{planet}에 내렸네. 거긴 아직 건물이 하나도 없어.
{planet} 도착했구나. 한 바퀴 둘러봐.
#player.arrives.ocean
바다 행성이네. 발 디딜 땅이 별로 없겠다.
> 같이 가자 [along] = 응. 나도 그 바다 행성까지 갈 수 있을지 볼게.
땅이 모자라면 토대로 바다를 메우면 돼.
바다 보러 간 거야?
> 바다 보러 왔어 = 실컷 보고 와.
> 자원 찾으러 왔어 = 바다 행성에서 쓸 만한 자원이 보이면 좋겠네.
{planet}에 공장 지을 땅은 좀 있어?
> 와서 같이 보자 [along] = 그럼 {planet}까지 갈 연료가 있는지 볼게.
> 땅이 적어 = 땅이 좁으면 공장 짓기 전에 매립부터 해야겠네.
바다 행성이구나. 짓기 전에 넓은 땅부터 찾아 봐.
{planet}에 내렸구나. 바다가 땅보다 훨씬 넓네.
{planet}엔 물이 많아서 처음 자리 잡기 좀 까다롭겠어.
#player.arrives.lava
{planet}엔 용암이 있구나. 뜨겁겠다.
> 같이 가자 [along] = 응. 나도 그 용암 행성에 갈 수 있는지 볼게.
용암이 있는 데는 지열 발전기를 놓을 수 있어.
{planet:은} 용암 때문에 밤에도 밝겠네.
용암 근처에 지열 발전기 놓을 만해?
> 자리 있어 = 잘됐네. 연료 없이도 전기가 나와.
> 마땅치 않아 = 그럼 다른 발전기를 놔야겠네.
{planet}에선 용암 빛이 멀리서도 보여?
> 와서 봐 [along] = 응. 먼저 연료가 충분한지 볼게.
> 밝아 = 그럼 용암을 이정표 삼아도 되겠네.
용암 행성이네. 보기만 해도 덥다.
#player.arrives.ice
얼음 행성이네. 춥겠다.
> 같이 가자 [along] = 그 얼음 행성까지 날아갈 수 있는지 볼게.
하얀 땅에 공장을 지으면 멀리서도 잘 보이겠다.
{planet}에 내렸네. 얼음 행성에 나도 합류할까?
> 같이 가자 [along] = 응. {planet}까지 갈 연료가 충분한지 볼게.
얼음 행성이면 고체 메탄이 있을 수도 있어. 찾아 봐.
얼음 행성이라 한적하겠네.
{planet}에 내렸구나. 얼음 위에 발자국이 남으면 재밌겠네.
#player.arrives.desert
사막이네. 지을 땅은 넓겠다.
> 같이 가자 [along] = 나도 그 사막 행성까지 갈 수 있는지 볼게.
사막에 벨트를 깔면 모래 위에 선을 그은 것 같겠네.
사막이구나. 물은 구하기 힘들겠네.
지평선까지 모래야?
> 모래뿐이야 = 그럼 지을 땅은 많겠네.
> 바위도 있어 = 벨트 놓을 때 좀 걸리적거리겠네.
{planet}에선 그늘 찾기 어렵겠다. 나도 같이 갈까?
> 같이 가자 [along] = 그 사막까지 갈 연료가 충분한지 볼게.
> 혼자 둘러볼게 = 알았어. 사막 구경 잘하고 와.
사막에 벨트를 깔면 멀리서도 잘 보이겠네.
사막이면 그늘도 없겠네.
#player.arrives.gas
가스 행성이네. 내릴 땅이 없을 텐데.
> 같이 가자 [along] = 가스 행성엔 못 내려. 다른 행성에 내릴 때까지 기다릴게.
가스 행성은 땅이 없어서 계속 떠 있어야 해.
가스 행성은 위에서 내려다보는 게 볼 만하지.
가스 행성에선 궤도 수집기로 수소를 모을 수 있어.
{planet:은} 가스 행성이네. 난 거기 착륙할 수 없어.
> 다음에 보자 = 응. 땅이 있는 행성에서 만나면 되겠네.
가스 행성 옆이구나. 연료 떨어지지 않게 조심해.
#player.arrives.green
{planet:은} 지을 땅이 좀 있네.
> 같이 가자 [along] = 나도 그 행성에 갈 수 있는지 확인할게.
{planet:은} 바다도 있고 땅도 있네.
{planet} 풍경은 좀 어때?
> 물가가 좋아 = 공장 짓기엔 아까운 데네.
> 나무가 많아 = 태울 나무는 넉넉하겠네.
{planet}에선 바닷가를 따라 걸어 볼 만하겠네.
{planet}에 공장을 짓는다면 물가가 좋겠어?
> 같이 고르자 [along] = 응. 그 행성까지 갈 연료부터 확인할게.
> 물가에 지을래 = 물 끌어다 쓰긴 편하겠네.
초록색 땅은 볼 때마다 반갑네. 천천히 둘러봐.
{planet:은} 땅도 있고 바다도 있어. 살 만하겠네.
#player.arrives.barren
{planet:은} 바람 한 점 없는 사막이네.
> 같이 가자 [along] = 그럼 출발 전에 연료부터 확인할게.
{planet:은} 바람이 없네. 자원은 좀 있으면 좋겠다.
{planet}에선 풍력 발전기를 써도 소용없겠네.
바람 없는 사막이네. 벨트 놓을 땅이 넉넉하면 좋겠네.
{planet}에 공장을 지으려면 풍력 말고 다른 전원이 필요해.
{planet}에선 풍력 발전기로 전기를 못 얻어.
> 합류해 [along] = {planet}까지 갈 수 있을지 확인해 볼게.
#player.star
{star}에 도착했구나.
다른 별로 넘어갔네. 무전은 그대로 들려.
{star}까지 갔구나. 꽤 멀리 갔네.
다른 별까지 갔네. 연료는 넉넉해?
> 넉넉해 = 그럼 돌아올 걱정은 없네.
> 좀 빠듯해 = 돌아오기 전에 꼭 채워.
별에서 별까지 가는 것도 일이네.
{star}까지 갔네. 난 아직 다른 항성계야.
네가 있는 항성계가 바뀌었네. {star} 쪽이구나.
#player.warp
워프하네. 빠르다.
워프하니까 순식간에 사라지네.
워프하는구나. 부럽다. 조금.
워프면 금방 도착하겠네.
워프만 있으면 옆 별도 금방이지.
네 메카가 워프 중이네. 금방 멀어지겠어.
네 메카가 워프를 시작했네. 먼 길도 금방 가겠어.
#power.cold
소형 핵융합 발전소에 연료봉이 부족해. {item} 공급부터 손보고 있어.
중수소 연료봉 공급이 끊겨서 {item} 생산을 준비 중이야.
소형 핵융합 발전소에 연료봉이 부족해. {item:을} 마련하려면 좀 걸리겠어.
소형 핵융합 발전소에 쓸 {item:이} 부족해.
소형 핵융합 발전소에 공급할 {item:이} 모자라서 전기가 걱정이야.
소형 핵융합 발전소 쪽은 {item} 공급이 문제네.
#power.spare
지금 쓸 전기는 충분해. 미리 발전기를 늘려 둘까?
> 발전 늘려 줘 [power] = 발전기를 더 놓을 수 있는지 볼게.
> 나중에 [later] = 응. 전력 얘기는 나중에 할게.
공장을 더 지으면 전기가 모자랄 수도 있어. 내가 도울까?
> 네가 맡아 [power] = 응. 발전기를 더 지어 볼게.
> 일단 놔둬 [later] = 응. 발전기 늘릴지는 나중에 정하자.
전기는 지금 있는 기계까진 괜찮아. 더 늘리긴 빠듯해.
전력에 여유가 별로 없어. 멈춘 기계가 켜지면 빠듯하겠네.
기계를 늘리기 전에 발전량부터 확인하는 게 좋겠어.
전력에 여유가 별로 없어. 발전기 놓을 자리를 찾아볼까?
> 발전 도와줘 [power] = 응. 발전기를 놓을 만한 곳부터 찾아볼게.
> 좀 있다가 [later] = 알았어. 당분간 전력 얘긴 안 꺼낼게.
#power.low
전기가 좀 모자라. 필요한 만큼의 {n}%야.
> 발전 좀 늘려 [power] = 발전 설비를 더 놓을 수 있는지 볼게.
> 내가 볼게 [later] = 그래. 당분간 전력 얘긴 미룰게.
전력이 모자라. 지금 필요한 양의 {n}%야.
필요한 전기의 {n}%만 들어와. 발전기를 더 지을까?
> 네가 맡아 [power] = 응. 발전기를 늘려 볼게.
> 일단 놔둬 [later] = 알았어. 발전기 얘긴 잠시 미룰게.
전기가 달려. 필요한 만큼의 {n}%밖에 안 나와.
전력 공급률이 {n}%야. 기계가 느려질 만하네.
전력 공급률이 {n}%야. 기계를 더 돌리면 빠듯하겠어.
전력 공급률이 {n}%네. 발전기가 더 필요할 수도 있겠어.
주 전력망에서 필요한 전기의 {n}%만 공급돼.
전력 공급률이 {n}%야. 전기 사용량을 좀 줄여도 되겠어.
전기가 모자라. 발전기를 늘릴 땐 같은 전력망에 연결해야 해.
주 전력망 공급률이 {n}%야. 발전기를 조금 더 지어 볼까?
> 늘려 줘 [power] = 전력을 보탤 자리가 있는지 살펴볼게.
> 나중에 [later] = 전력 보강은 지금 시작하지 않을게.
전력이 좀 빠듯하네. 필요한 양의 {n}%야. 내가 발전기 자리를 볼까?
> 살펴봐 줘 [power] = 발전기를 놓을 만한 곳부터 찾아볼게.
> 좀 더 볼게 [later] = 알았어. 전력 얘기는 잠깐 미뤄 둘게.
지금 전기가 {n}%만큼 들어와. 발전기 더 놓는 일은 내가 맡을까?
> 맡아 줘 [power] = 전기 모자란 곳에 발전기를 놓을 수 있는지 볼게.
> 아직 괜찮아 [later] = 그럼 발전기를 더 놓는 일은 보류할게.
주 전력망에 전기가 조금 모자라. 공급률은 {n}%야.
전력 공급률이 {n}%까지 떨어져 있어. 더 켤 설비가 있으면 빠듯하겠네.
#power.out
전력 공급률이 {n}%야. 발전기부터 늘릴까?
> 늘려 줘 [power] = 전력이 부족하니 발전기를 더 지어 볼게.
> 내가 할게 [later] = 그래. 발전은 네가 맡는 걸로 알게.
전력 공급률이 {n}%야. 기계들이 제 속도를 못 내고 있어.
전기가 많이 모자라. 필요한 만큼의 {n}%야.
전기가 급해. 지금 전력 공급률이 {n}%야.
> 발전기 지어 줘 [power] = 발전기를 놓을 만한 곳부터 볼게.
> 나중에 [later] = 알았어. 발전 얘기는 당분간 미룰게.
전력 공급률이 {n}%야. 큰 기계는 나중에 짓는 게 좋겠어.
전력 공급률이 {n}%밖에 안 돼. 공장이 많이 느리겠네.
발전기부터 늘려야겠어. 전력 공급률이 {n}%야.
필요한 전기의 {n}%만 들어오네.
주 전력망의 전력 공급률이 70%도 안 돼.
전력 공급률이 {n}%야. 재료가 충분해도 생산이 느리겠네.
전력 공급률이 {n}%야. 전기를 덜 쓰면 좀 나아지겠어.
전력 공급률이 {n}%야. 발전기는 전기가 모자란 전력망에 연결해야 해.
전기가 크게 모자라. 지금 {n}%야. 내가 발전기를 더 놓아 볼까?
> 더 놔 줘 [power] = 발전기를 더 지을 수 있는지부터 확인할게.
> 내가 볼게 [later] = 그래. 전력망은 네가 먼저 보는 걸로 알게.
주 전력망에 전기가 {n}%밖에 안 들어와. 내가 전력 보강을 맡을까?
> 보강해 줘 [power] = 전기 모자란 쪽에 발전기를 세울 방법을 찾아볼게.
> 괜찮아 [later] = 그럼 전력 보강 요청은 미뤄 둘게.
전력 공급률이 {n}%네. 내가 발전기 놓을 곳을 찾을까?
> 찾아 줘 [power] = 발전기 자리랑 필요한 재료부터 살펴볼게.
> 나중에 해 [later] = 알았어. 지금은 전력 보강을 미뤄 둘게.
#power.build
{what:을} 새로 지었어.
{what:을} 지었어. 전기가 충분한지는 아직 몰라.
{what:을} 놓았어. 같은 전력망에 있어야 전기를 나눠 써.
{what:을} 세웠어. 전기 모자라던 기계가 빨라지면 좋겠네.
전력이 모자라서 {what} 하나를 더 세웠어.
{what} 건설은 끝났어. 전기가 얼마나 늘지는 좀 봐야겠네.
#power.back
전력은 좀 나아졌어.
필요한 전기의 97% 이상이 다시 들어와.
전기가 아까보다 낫네.
이제 필요한 전기는 거의 다 나와.
전력 공급률이 다시 97% 이상이야. 오래가면 좋겠다.
주 전력망에 전기가 거의 다 들어와.
전력 공급률이 올랐어. 전기를 덜 써도 이렇게 돼.
전력 공급이 나아졌으니 기계도 좀 빨라지겠네.
전기는 거의 회복됐어. 기계가 아직 느리면 재료도 확인해 봐.
주 전력망 공급률이 97% 이상으로 돌아왔어.
전기가 다시 필요한 만큼에 가까워졌어.
아까 부족하던 전기는 지금 거의 다 들어와.
전력 공급률이 올라왔어. 지금은 97% 이상이야.
아까랑 달리 지금은 주 전력망에 전기가 거의 다 들어오네.
전기가 당장 모자란 고비는 넘긴 것 같아.
#fuel.low
나 에너지 얼마 안 남았어.
나 조금 지쳤어. 에너지가 떨어져 가.
내 에너지가 좀 낮아. 곧 채워야 해.
내 에너지가 5분의 1도 안 남았어.
나 충전 좀 해야겠어.
내 메카도 슬슬 충전할 때가 됐어.
내 에너지가 20%도 안 남았네.
#fuel.out
내 에너지가 거의 바닥이야.
나 충전이 급해. 움직일 힘이 얼마 없어.
내 에너지가 3%도 안 남았어.
나 이제 거의 못 움직여. 충전부터 해야 해.
내 에너지가 얼마 안 남았어. 연료를 챙겨야겠네.
내 메카에 에너지가 3%도 안 남았어.
내 에너지가 바닥을 보여. 이대로는 멀리 못 가겠네.
#fuel.ok
충전했어. 이제 좀 움직일 만해.
에너지 급한 건 해결했어.
충전됐어. 다시 움직일 수 있겠네.
이제 움직일 힘은 있어.
에너지 채웠어. 이제 기운이 좀 나네.
내 에너지가 좀 찼어. 급한 고비는 넘겼네.
내 메카에 에너지가 돌아왔어.
#player.energy
너 에너지 얼마 안 남았어.
네 메카 에너지가 거의 바닥이야. 연료도 한번 봐.
네 에너지가 10%도 안 남았어.
멀리 가기 전에 에너지부터 채워.
네 메카에 남은 에너지로는 멀리 가기 어렵겠어.
네 메카 에너지 확인해. 거의 바닥이야.
네 메카에 에너지가 10%도 안 남았어.
네 메카 에너지가 바닥에 가까워. 비행은 조심해야겠네.
네 에너지가 10% 밑으로 떨어졌어. 연료가 모자랄지도 몰라.
네 메카 충전량이 낮아. 멀리 가긴 힘들겠어.
네 메카도 슬슬 충전할 때가 됐네.
에너지가 얼마 안 남았네. 네 메카 연료칸이 비었을지도 모르겠어.
#player.hp
네 메카 내구도 확인해. 위험해.
일단 물러나. 메카가 많이 다쳤어.
네 메카 내구도가 낮아. 일단 물러나는 게 좋겠어.
네 메카 내구도가 많이 낮아.
네 메카가 많이 망가졌어. 안전한 데서 수리부터 해.
네 메카 내구도가 30%도 안 남았어.
네 메카 내구도가 삼분의 일도 안 남았네.
네 메카가 많이 상했어. 공격을 더 받으면 위험하겠네.
네 메카 내구도가 30% 밑으로 내려갔네.
#player.dead
네 메카가 부서졌어. 괜찮아?
> 복귀할게 = 응. 복귀하면 다시 보겠네.
> 좀 쉬고 올게 = 그래. 천천히 와.
쓰러졌네. 천천히 일어나.
네 메카가 부서졌네. 돌아오면 다시 보겠지.
메카가 부서졌네. 복귀는 천천히 해도 돼.
네 메카가 망가지는 걸 봤어. 좀 놀랐네.
네 메카가 파괴됐어. 돌아오면 천천히 해.
네 메카가 망가졌네. 무리할 필요 없어.
네 메카가 부서졌어. 정신없었겠다.
네 메카가 못 움직이게 됐네. 다급하게 굴 필요 없어.
#player.respawn
일어났네. 다행이야.
다시 일어났네. 천천히 가도 돼.
복귀했구나. 무리하지 마.
살아났구나. 메카는 괜찮아?
> 괜찮아 = 메카가 괜찮다니 다행이네.
> 손봐야 해 = 그럼 수리부터 하고 움직여.
돌아왔네. 이번엔 조심해.
네 메카가 다시 움직이는구나.
네 메카가 복구됐네. 천천히 시작해도 돼.
돌아왔네. 네 메카가 부서져서 걱정했어.
#enemy.attack
공격 경보가 있었어. 나는 싸울 줄 몰라.
공격 경보가 왔어. 공장에 피해가 없으면 좋겠네.
공격 경보가 있었어. 포탑은 괜찮아?
> 멀쩡해 = 포탑이 멀쩡하다니 다행이네.
> 부족해 = 포탑이 모자라면 적이 공장까지 들어올까 걱정이네.
다크 포그가 공격해 왔어. 전투는 내가 맡기 어려워.
다크 포그 공격이 있었어. 설비는 괜찮을지 모르겠다.
다크 포그가 공격했네. 난 방어를 도울 수 없어.
다크 포그 공격 경보가 잡혔어.
#enemy.hit
공격받아서 {what:이} 부서졌어.
{what:이} 파괴됐어. 포탑이 더 있어야겠어.
적한테 {what:을} 잃었어.
부서진 건 {what:이야}. 다시 지어야겠네.
다크 포그가 {what:을} 부쉈어.
공격으로 {what:을} 잃었어. 주변도 위험하겠네.
{what:이} 다크 포그 공격을 버티지 못했어.
#enemy.end
공격 경보가 잠잠해졌네. 끝난 것 같아.
공격이 끝났나 봐. 많이 안 부서졌으면 좋겠다.
공격 경보가 잦아들었어.
적이 좀 잠잠해졌어. 지금 공장 피해를 확인해 봐도 좋겠네.
적이 조용해졌네. 공장에 부서진 데가 없으면 좋겠다.
공격 경보가 멎었어. 일단은 잠잠하네.
#fog.far
공격받은 곳엔 당분간 안 갈게.
{planet}에서 공격이 있었어. 그 근처 일은 미뤘어.
공격받은 곳을 피하느라 일이 좀 늦어질 수 있어.
공격받은 곳엔 안 갈게. 난 싸울 수가 없거든.
공격받은 곳은 위험해서 한동안 피해 갈게.
다크 포그가 공격한 구역엔 당분간 가까이 안 갈 거야.
#fog.rest
공격으로 공장이 많이 망가져서 수리를 30분 미뤘어.
{planet}에서 공장 한 곳이 크게 망가졌어. 수리는 잠시 미뤘어.
공격받은 공장은 30분 동안 고치러 가지 않을게.
공장 한 곳에 부서진 기계가 많아. 바로 고치긴 위험해.
부서진 공장은 30분 뒤에나 손볼 수 있어. 생산에 지장이 있겠네.
공격 피해가 커서 복구는 30분 뒤로 미뤘어.
다크 포그 피해가 심해서 30분 동안 수리를 보류했어.
#fog.mend
공격으로 부서진 내 설비를 다시 짓고 있어.
내가 지은 설비가 부서져서 다시 놓는 중이야.
공격받은 내 설비를 고치기 시작했어.
내가 지은 설비가 망가져서 다시 짓는 중이야.
다크 포그가 부순 내 설비를 복구하는 중이야.
공격으로 비어 버린 내 설비 자리를 다시 채우고 있어.
내 공장에서 공격받은 부분은 지금 복구 중이야.
#fog.mended
공격으로 부서졌던 내 설비 {n}개를 다시 지었어.
공격받은 내 설비 {n}개를 고쳤어.
공격으로 망가진 내 설비 {n}개를 다시 세웠어.
부서진 내 설비를 손봤어. {n}개를 다시 지었어.
다크 포그한테 잃은 설비 중 {n}개를 복구했어.
공격 피해를 본 내 설비를 {n}개 다시 세웠어.
공격으로 잃었다가 다시 지은 설비가 {n}개야.
#fog.site
이번엔 채굴기를 안전하게 놓을 곳을 못 찾았어.
{planet}에서 살펴본 광맥 근처에 적이 있어.
적이 가까워서 이번엔 채굴기를 못 놓겠어.
채굴기 놓을 곳을 찾으려면 적이 없는 광맥부터 봐야겠어.
{planet}에선 적을 피해 채굴기를 놓을 자리가 더 필요해.
광맥 근처에 적이 있어. 다른 데서 캘 수 있으면 좋겠네.
#clean.mine
{item} 캐던 채굴기는 걷어 왔어.
{item} 광맥이 다 닳아서 채굴기 한 대를 거뒀어.
{item} 캐던 자리에 있던 채굴기는 거뒀어.
{item} 캐던 채굴기를 철거했어. 이제 캘 게 없더라.
다 캔 {item} 광맥에서 채굴기를 거뒀어.
{item:이} 떨어진 곳에 있던 채굴기는 치웠어.
#clean.lot
{item:은} 이제 벨트로 나오니까 임시 설비는 걷었어.
{item:이} 벨트로 들어와서 임시 생산 설비는 정리했어.
벨트에서 {item:이} 잘 나와서 손으로 채우던 쪽은 거뒀어.
{item} 나오는 벨트가 생겨서 임시로 쓰던 설비를 치웠어.
{item:을} 벨트로 받게 돼서 임시 설비는 거뒀어.
{item} 공급이 벨트로 바뀌어서 먼저 쓰던 임시 설비를 철거했어.
#vein.low
{item} 광맥 한 곳이 거의 바닥났어.
{item} 캐는 곳 한 군데는 계속 캐면 20분도 못 버티겠어.
{item} 채굴기 한 대가 캘 수 있는 양이 얼마 안 남았어.
{item} 광맥 한 곳이 거의 바닥났어. 공급이 줄 수도 있겠네.
{item} 캐는 곳 하나가 거의 비었어. 다른 광맥이 필요하겠네.
내 채굴기 근처에 {item:이} 얼마 안 남았어.
{item} 광맥을 거의 다 캤어.
한 곳에서 캘 수 있는 {item:이} 얼마 안 남았네.
{item} 캐는 곳 한 군데가 곧 바닥날 것 같아.
{item} 캐는 곳 하나는 지금 속도면 20분도 안 남았어.
{item} 채굴기 한 대는 곧 자리를 옮겨야 할지도 모르겠어.
{item} 광맥 하나가 얼마 안 남았어. 다른 데도 봐 둬야겠네.
{item} 캐는 데 한 곳이 슬슬 바닥을 보이네.
{item:을} 계속 이만큼 캐면 한 곳은 20분 안에 바닥나겠어.
#vein.out
{item} 채굴기 한 대가 더 캘 광맥이 없어.
{item} 채굴기 한 대가 광맥에 닿지 않아. 공급량이 줄겠네.
{item} 캐던 채굴기 한 대가 더 캘 게 없네.
{item} 캐던 곳 하나가 다 떨어졌어.
{item} 채굴기 하나는 근처 광맥을 다 캤어.
내 채굴기 한 대는 닿는 곳에 {item:이} 안 남았어.
{item} 채굴기 한 대가 닿는 곳엔 광맥이 안 남았어.
{item} 캐던 채굴기 하나가 빈 땅만 보고 있네.
{item} 캐는 곳 하나는 이제 더 나올 게 없어.
{item} 채굴기 한 대 밑에 광맥이 다 떨어졌어.
{item} 채굴기 한 대는 옮겨야 다시 캐겠어.
{item} 캐던 곳 한 군데서 광맥이 다 사라졌어.
{item} 채굴기 하나는 전기가 들어와도 캘 게 없겠어.
#error
내 작업 중에 오류가 났어. 다시 해 볼게.
작업에 오류가 났어. 다시 시도하려고 해.
내가 일하다 오류가 났어. 조금 있다 다시 해 볼게.
작업 중에 오류가 나서 잠깐 멈췄어. 다시 해 볼게.
내 작업에 문제가 생겼어. 잠깐 쉬었다 다시 시도할게.
작업 중 오류가 났어. 하던 일을 다시 시도해 볼게.
내 작업에 문제가 생겨서 다시 시도하는 중이야.
#error.stop
오류가 나서 일을 멈췄어. 다시 해 볼까?
> 다시 일해 [work] = 다시 일해 볼게.
> 다른 일 하자 [goal] = 동료 창에서 새로 맡길 일을 골라 줘.
오류 때문에 멈췄어. 다른 일로 바꿀까?
> 목표 바꾸자 [goal] = 동료 창을 열었어. 목표를 다시 정하면 돼.
> 그대로 쉬어 [rest] = 일은 멈춘 채로 둘게.
오류가 계속 나서 일단 멈췄어.
오류 때문에 작업을 멈췄어. 아직 끝내지 못했네.
내 쪽에서 문제가 생겨서 일을 멈췄어.
오류가 나서 작업을 중단했어. 하던 일은 아직 못 끝냈어.
#stalled
10분째 내 작업 상태가 그대로야. 뭔가 막힌 것 같아.
10분 동안 내 작업에 별 변화가 없네.
내가 맡은 일이 10분째 제자리야.
내 작업이 10분째 그대로야. 다른 일부터 할까?
> 일 바꾸자 [goal] = 동료 창에서 내 목표를 바꿀 수 있어.
> 잠깐 쉬어 [rest] = 알았어. 잠깐 쉴게.
> 계속해 [work] = 알았어. 조금 더 해 볼게.
10분째 제자리야. 내 작업에 진척이 없네.
내가 하는 일이 10분째 같은 상태야. 확인이 필요하겠어.
10분째 내 작업 상태가 그대로야. 어디서 막혔나 봐.
#tech
{tech} 연구 끝났어.
{tech} 연구 끝났어. 다음은 뭐 할까?
> 직접 고를게 [tech] = 연구 화면을 열었어.
> 네가 정해 [pick] = 알았어. 다음 연구는 내가 고를게.
> 나중에 [later] = 그래. 나중에 골라도 돼.
{tech} 연구 끝. 남은 연구가 하나 줄었네.
방금 {tech} 연구가 끝났어.
{tech} 연구가 끝났어. 연구 목록에서 결과를 볼 수 있어.
{tech} 연구가 끝났네. 어디에 쓸지 궁금하다.
{tech} 연구가 끝났어. 이 기술이 필요한 연구도 확인해 봐.
#tech.1001
{tech} 연구를 마쳤어. 전기를 쓸 수 있겠네.
이제 {item:을} 만들 수 있어.
{item:을} 세우면 바람으로 전기를 얻어.
바람이 없는 행성에선 {item:을} 세워도 소용없겠네.
이제 전기를 쓸 수 있어. 좀 공장다워지겠네.
광맥 위에 채굴기를 놓고 전기만 이으면 알아서 캐.
{item} 덕에 발전용 연료를 아낄 수 있겠네.
전자기학 끝났어. 이제 시작이야.
이제 풍력 발전기랑 채굴기를 지을 수 있어.
채굴기를 만들 수 있으니 손으로 캘 일이 줄겠네.
#tech.1002
이제 파란색 큐브를 만들 수 있어. 연구소에서 만들면 돼.
파란 큐브를 만들려면 자기 코일이랑 회로 기판이 필요해.
파란 큐브를 쓰는 연구도 할 수 있겠네.
전자기 매트릭스 연구 끝났어. 이제 연구소를 지을 수 있어.
연구소에 필요한 큐브가 들어가면 연구가 진행돼.
파란 큐브를 만들 연구소랑 연구할 곳은 가까이 두면 편하겠네.
파란색 큐브는 자기 코일이랑 회로 기판으로 만들어.
#tech.1101
{tech} 연구 끝났어. 이제 {item:을} 만들 수 있어.
이제 무선으로 네 메카를 충전할 수 있어.
{item} 근처에서 네 메카를 충전할 수 있겠네.
자주 가는 데에 무선 동력 타워를 세워 두면 편해.
전기가 들어오는 무선 동력 타워 옆에 서면 네 메카가 충전돼.
무선 동력 타워는 메카를 충전할 때 전기를 꽤 먹어.
{item:은} 자주 다니는 길에 세우면 편하겠어.
{tech} 연구 끝났어. 무선 동력 타워를 쓸 수 있어.
#tech.1102
{tech} 연구를 마쳤어. {item:을} 지을 수 있겠네.
이제 원유를 정제해서 수소를 얻을 수 있어.
이제 원유가 필요해. 나오는 데를 찾아봐야겠네.
원유 정제소는 수소가 꽉 차면 멈춰. 뺄 데도 있어야 해.
원유는 나오는 자리에만 원유 추출기를 놓을 수 있어.
원유를 정제하면 정제유랑 수소가 나와. 둘 다 꺼낼 길이 필요해.
이제 원유를 뽑아서 정제할 수 있어.
원유를 정제하면 정제유랑 수소가 같이 나와.
#tech.1103
{tech} 연구 끝났어. 남는 정제유를 쓸 데가 생겼네.
원유 정제소에서 정제유를 분해하면 {item:이} 나와.
정제유를 분해할 때도 수소가 들어가네.
정제유를 분해하면 수소 말고 활성 흑연도 나오네.
정제유를 분해해서 얻은 수소를 다시 넣어도 되겠네.
이제 정제유로 수소를 더 만들 수 있어.
정제유를 분해하려면 수소도 조금 넣어 줘야 해.
원유 정제소에서 정제유를 분해할 때 수소를 넣으면 넣은 양보다 더 나와.
정제유를 분해하면 활성 흑연도 같이 나와.
#tech.1104
{tech} 연구를 마쳤어. 정제유 생산에 쓸 수 있어.
이제 수소를 써서 {item:을} 더 만들 수 있어.
정제유를 늘릴 방법이 생겼어.
{item} 생산을 늘리려면 석탄도 필요하겠네.
새 정제법에 남는 수소를 쓸 수 있겠어.
정제유에 석탄이랑 수소를 보태서 정제유를 늘릴 수 있어.
복원 정제에는 정제유랑 수소 말고 석탄도 들어가.
수소가 남으면 정제유 만드는 데 써도 돼.
#tech.1111
{tech} 연구가 끝났어. 빨간 큐브를 만들 수 있어.
이제 빨간색 큐브도 만들 수 있어.
빨간 큐브를 만들려면 수소가 필요해.
{item} 만들 활성 흑연도 챙겨야겠네.
빨간색 큐브에 쓸 수소는 원유를 정제해서 구할 수 있어.
에너지 매트릭스 연구 끝났어. 수소가 많이 들 거야.
빨간색 큐브는 활성 흑연이랑 수소로 만들어.
#tech.1120
{tech} 연구로 {item} 만드는 법이 생겼어.
이제 {item:으로} 물을 퍼 올릴 수 있어.
{item:은} 물을 쓸 공장 가까이에 두면 편하겠네.
이제 물을 퍼 올릴 수 있어. 물가에 액체 펌프를 놓으면 돼.
{item} 돌릴 전기를 물가까지 끌어와야겠네.
{item}에서 나오는 물도 벨트로 나를 수 있어.
이제 저장 탱크랑 액체 펌프를 지을 수 있어.
물이랑 원유를 담아 둘 저장 탱크가 생겼네.
수소나 정제유가 남으면 저장 탱크에 모아 두면 돼.
#tech.1121
{tech} 연구를 마쳤어. 플라스틱도 만들 수 있네.
이제 화학 정제소도 지을 수 있어.
{item}에 정제유를 넣으려면 벨트를 연결해야겠네.
{item:은} 제법 커서 넓은 땅이 필요하겠어.
{tech} 연구 끝났어. 정제유 쓸 데가 늘겠네.
이제 플라스틱이랑 황산을 만들 수 있어.
플라스틱은 정제유랑 활성 흑연으로 만들어.
황산을 만들려면 물이랑 돌도 필요해.
#tech.1122
이제 유기 결정을 만들 수 있어.
{tech} 연구가 끝났어. 유기 결정 제조법이 열렸네.
화학 정제소에서 유기 결정을 만들 수 있겠네.
유기 결정 만드는 데 물도 쓰네. 물가가 편하겠어.
유기 결정에 쓸 정제유도 남겨 둬야겠네.
유기 결정에는 플라스틱이 들어가.
유기 결정은 노란색 큐브를 만드는 데 필요해.
화학 정제소에서 유기 결정을 만들 땐 물도 필요해.
#tech.1123
이제 조립기로 {item:을} 만들 수 있어.
이제 티타늄 결정을 만들 수 있어.
유기 결정을 써서 {item:을} 만들 수 있네.
티타늄 결정 하나에 티타늄 주괴가 세 개 들어.
{item:은} 노란 큐브 만들 때 쓰겠네.
{tech} 연구 끝났어. 노란 큐브에 쓸 티타늄 결정이네.
노란색 큐브에 들어갈 티타늄 결정을 만들 수 있게 됐어.
#tech.1124
이제 노란 큐브를 쓰는 연구도 할 수 있겠네.
이제 노란색 큐브도 연구소에서 만들 수 있어.
노란색 큐브부터는 티타늄이 꼭 있어야 해.
노란 큐브를 만들려면 티타늄 결정도 필요하네.
노란색 큐브는 다이아몬드랑 티타늄 결정으로 만들어.
구조 매트릭스 연구 끝났어. 티타늄이 많이 들 거야.
#tech.1125
카시미르 결정 연구 끝났어. 재료가 만만치 않아.
{item:을} 만들려면 수소가 많이 들겠네.
이제 카시미르 결정을 만들 수 있어.
카시미르 결정은 차원 필터를 만들 때 쓰겠네.
{item} 생산은 수소를 쉽게 구할 수 있는 곳이 좋겠어.
카시미르 결정에는 수소가 많이 들어.
카시미르 결정에는 그래핀도 들어가.
카시미르 결정은 차원 필터에 들어가.
#tech.1126
{tech} 연구 끝났어. 티타늄 유리도 만들 수 있네.
이제 티타늄 유리를 만들 수 있어.
티타늄 유리를 만들 땐 물도 필요하네.
티타늄 유리에 카시미르 결정을 더하면 차원 필터가 돼.
유리 종류가 하나 더 늘었네. 이번 건 티타늄이 들어가.
티타늄 유리를 만들려면 물도 있어야 해.
티타늄 유리는 나중에 차원 필터에 들어가.
#tech.1131
그래핀 만드는 법이 열렸네.
이제 그래핀을 만들 수 있어.
{tech} 연구를 마쳤어. 화학 정제소에서 그래핀을 만들 수 있어.
활성 흑연으로 그래핀을 만들 때는 황산도 필요해.
{tech} 연구 끝났어. 그래핀 쓸 데가 꽤 많아.
그래핀은 탄소 나노튜브에 들어가네.
그래핀은 활성 흑연이랑 황산으로 만들어.
그래핀 때문에 활성 흑연이 더 많이 들겠네.
솔라세일을 만들려면 그래핀이 있어야 해.
#tech.1132
이제 탄소 나노튜브도 만들 수 있네.
{tech} 연구 끝났어. 탄소 나노튜브 제조법이 열렸어.
탄소 나노튜브는 화학 정제소에서 만들면 돼.
탄소 나노튜브 만드는 데 티타늄도 들어가네.
이제 탄소 나노튜브를 만들 수 있어. 프레임 재료에 들어가.
탄소 나노튜브에는 그래핀이 들어가.
그래핀으로 탄소 나노튜브를 만들 땐 티타늄도 필요해.
#tech.1134
{tech} 연구가 끝났어. {item:을} 만들 수 있어.
이제 수소에서 중수소를 걸러 낼 수 있어.
{item:은} 수소가 많이 나오는 곳에 두면 편하겠다.
{item}에 수소를 넣으면 일부가 중수소로 바뀌어.
분별기에 수소를 계속 흘리면 중수소가 조금씩 나와.
분별기에 수소가 빨리 들어갈수록 중수소도 많이 나와.
중수소는 소형 핵융합 발전소에 넣을 연료봉에 들어가.
#tech.1142
이제 소형 입자 충돌기를 만들 수 있어.
소형 입자 충돌기를 돌리려면 전력에 여유가 있어야겠네.
소형 입자 충돌기는 커서 자리를 넓게 잡아야 해.
{tech} 연구 끝났어. 소형 입자 충돌기로 중수소도 만들 수 있겠네.
이제 소형 입자 충돌기를 지을 수 있어.
소형 입자 충돌기 연구 끝났어. 전기를 엄청 먹는 기계야.
소형 입자 충돌기로도 중수소를 만들 수 있어.
#tech.1143
{item:은} 소형 입자 충돌기에서 만들 수 있어.
{item:을} 만들려면 중수소가 필요해.
{item:은} 중력 렌즈에 들어가네.
기묘체 연구가 끝났어.
기묘체는 중력 렌즈를 만들 때 쓰여.
기묘체에는 입자 용기가 들어가.
기묘체를 만들려면 중수소도 모아야 해.
기묘체는 소형 입자 충돌기에서 만들어.
#tech.1144
인공 태양 연구 끝났어. 이름부터 거창하네.
이제 인공 태양을 지을 수 있어.
인공 태양은 연료만 있으면 밤에도 전기를 만들어.
인공 태양은 연료 만드는 게 제일 일이야.
인공 태양에는 반물질 연료봉을 넣어.
인공 태양은 연료봉만 챙기면 밤에도 발전하겠네.
인공 태양을 연구했어. 이제 땅에도 태양을 놓을 수 있네.
#tech.1151
이제 {item:을} 만들어서 벨트 위 재료에 뿌릴 수 있어.
이제 재료에 가속제를 뿌릴 수 있어.
가속제는 벨트에 스프레이 분사기를 놓아서 뿌려.
가속제를 뿌리면 기계가 전기를 더 먹어. 전력도 봐.
{item} 만들 석탄도 남겨 둬야겠네.
가속제를 뿌리면 더 빨리 만들거나 더 많이 만들 수 있어.
#tech.1152
{item} 만드는 법도 열렸네.
가속제 MK.II 연구 끝났어. 효과가 더 좋아.
이제 가속제 MK.II를 만들 수 있어.
{item:을} 만들 때 다이아몬드도 들어가네.
가속제 MK.II에는 다이아몬드가 들어가.
가속제 MK.I은 가속제 MK.II를 만들 때도 들어가.
가속제 MK.II에 다이아몬드를 갈아 넣을 줄은 몰랐네.
#tech.1153
가속제 MK.III 연구 끝났어. 제일 좋은 거야.
{item} 제조법까지 열렸어.
새 가속제를 만들려면 탄소 나노튜브도 필요해.
가속제 MK.III은 만들기까지 손이 많이 가네.
가속제 MK.III까지 연구했어. 가속제 연구는 이게 끝이네.
이제 가속제 MK.III을 뿌릴 수 있어.
가속제 MK.III에는 탄소 나노튜브가 들어가.
#tech.1201
{item:을} 만들 수 있어. 손으로 만들 일이 줄겠네.
{item}에 재료를 넣을 분류기도 필요하겠네.
이제 조립기로 부품 공장을 지을 수 있어.
기어 같은 건 이제 손으로 안 만들어도 돼.
{item:을} 여러 대 돌리려면 전기가 충분해야겠어.
이제 조립기를 쓸 수 있어. 손이 좀 편해지겠네.
손으로 만들던 부품은 이제 조립기에 맡길 수 있어.
조립기에는 재료를 넣어 줄 분류기도 달아야 해.
#tech.1202
더 빠른 조립기인 {item:을} 만들 수 있어.
기존 조립기를 {item:으로} 바꿀 수 있겠네.
새 조립기는 더 빠르니까 재료도 더 자주 넣어야겠네.
{item:을} 쓰면 같은 자리에서 더 많이 만들 수 있어.
조립기를 바꾸기 전에 전력에 여유가 있는지 봐 둬.
{tech} 연구 끝났어. 조립기 MK.II를 쓸 수 있네.
이제 더 빠른 조립기를 지을 수 있어.
조립기가 빨라지면 재료도 더 빨리 바닥나겠네.
조립기를 MK.II로 바꾸면 같은 자리에서 더 많이 나와.
#tech.1203
이제 더 빠른 {item:을} 만들 수 있어.
{tech} 연구 끝났어. 새 조립기는 전기를 더 쓰겠네.
{item:을} 쓰면 같은 양을 더 적은 기계로 만들 수 있겠네.
{tech} 연구 끝났어. 조립기 MK.III은 만들 때 재료가 꽤 들겠네.
조립기 MK.III을 만들려면 양자 칩도 필요해.
조립기가 빨라도 재료가 안 오면 소용없어.
조립기 MK.III은 전기도 더 먹어.
#tech.1302
이제 프로세서를 만들 수 있어. 앞으로 계속 쓰게 될 거야.
이제 {item:을} 조립할 수 있어.
{tech} 연구 끝났어. 회로 기판도 더 필요하겠네.
프로세서는 보라 큐브를 만들 때도 쓰겠네.
프로세서 연구 끝났어.
프로세서는 회로 기판이랑 미정질 부품으로 만들어.
보라색 큐브를 만들려면 프로세서가 필요해.
#tech.1303
양자 칩 연구 끝났어. 이건 아껴 써야 해.
이제 양자 칩을 만들 수 있어.
양자 칩을 만들려면 프로세서도 있어야 해.
{tech} 연구 끝났어. 초록 큐브에 들어갈 칩이네.
양자 칩은 재료가 많아서 미리 모아 두면 편하겠네.
양자 칩에는 프로세서가 들어가.
초록색 큐브를 만들려면 양자 칩이 있어야 해.
#tech.1304
{item:을} 만들 수 있게 됐어.
고급 채굴기를 만들 수 있으니 광산을 다시 손봐도 되겠어.
{item:을} 쓰면 광석을 더 빨리 캘 수 있겠네.
{tech} 연구가 끝났어. 채굴 속도를 올리면 전기도 더 들겠네.
{item}에서 캔 광석은 화물 드론으로도 나를 수 있어.
이제 고급 채굴기를 지을 수 있어. 한 번에 넓게 캐.
화물 드론은 고급 채굴기에서 직접 광석을 가져갈 수 있어.
고급 채굴기는 전기를 많이 먹어.
#tech.1311
이제 {item:을} 만들 수 있네.
{tech} 연구를 마쳤어.
{item:은} 프로세서에 들어가는 부품이야.
{item} 만드는 데 구리 주괴도 필요하네.
{item:은} 프로세서 만들 곳 옆에서 조립하면 편하겠다.
{tech} 연구 끝났어. 미정질 부품에 고순도 규소가 들어가.
이제 프로세서에 들어갈 미정질 부품을 만들 수 있어.
미정질 부품은 고순도 규소랑 구리 주괴로 만들어.
미정질 부품을 만들려면 고순도 규소부터 모아야겠어.
#tech.1312
보라 큐브를 만들려면 프로세서가 필요하네.
{item} 만드는 법까지 열렸네.
보라 큐브를 만들 연구소에도 전기를 연결해야겠네.
이제 보라색 큐브 차례야. 프로세서가 많이 들어.
정보 매트릭스 연구 끝났어. 슬슬 복잡해지네.
보라색 큐브에는 입자 광대역도 들어가.
보라색 큐브도 연구소에서 만들 수 있어.
#tech.1401
{tech} 연구 끝났어. 광석을 자동으로 녹일 수 있어.
광석 녹이는 건 이제 제련기가 해.
이제 광석을 녹일 {item:을} 만들 수 있어.
철이랑 구리는 제련기를 따로 두는 게 편해.
{item}에 광석을 넣을 벨트도 준비해야겠네.
자동 야금술 연구 끝났어. 이제 손으로 안 녹여도 돼.
제련기는 광산 가까이에 두면 벨트가 덜 들어.
#tech.1402
{item:을} 만들 수 있어. 빨간 큐브에 쓰겠네.
{tech} 연구 끝났어. {item:은} 발전기 연료로도 쓸 수 있어.
제련기에서 석탄으로 {item:을} 만들 수 있겠네.
석탄을 가공할 제련기도 있어야겠네.
{item} 생산을 늘리면 석탄도 더 캐야겠네.
이제 활성 흑연이랑 고순도 규소를 만들 수 있어.
석탄을 구우면 활성 흑연이 돼. 빨간색 큐브에 필요해.
{tech} 연구 끝났어. 제련기에서 만들 수 있는 게 늘었네.
활성 흑연은 연료로 태우기에도 좋아.
고순도 규소는 쓸 데가 많아. 넉넉히 만들어.
#tech.1403
이제 활성 흑연으로 {item:을} 만들 수 있어.
이제 다이아몬드를 만들 수 있어.
다이아몬드는 노란 큐브 만들 때도 쓰겠네.
다이아몬드를 만들 제련기는 활성 흑연 만드는 곳 옆이 편하겠어.
활성 흑연을 제련기에 넣으면 다이아몬드가 나와.
제련기에서 보석이 나오는 건 좀 신기하네.
다이아몬드는 노란색 큐브에 들어가. 미리 만들어 두면 편하지.
활성 흑연이 남으면 다이아몬드로 바꿔 두면 돼.
#tech.1411
이제 강철을 만들 수 있어.
{tech} 연구를 마쳤어. {item:을} 만들 수 있겠네.
강철이 필요하면 나한테 맡겨도 돼.
> 목표를 볼게 [goal] = 동료 창에서 강철을 생산 목표로 고를 수 있어.
> 아직 괜찮아 = 그래. 강철은 나중에 필요할 때 정해도 돼.
강철을 만들려면 철 주괴도 남겨 둬야겠네.
공장 짓는 데 강철 들어갈 일이 많아.
강철용 제련기는 철 주괴가 나오는 곳 옆이 좋겠어.
철 주괴 세 개를 녹이면 강철 하나가 나와.
강철 때문에 철 주괴가 더 빨리 없어지겠네.
#tech.1412
{tech} 연구 끝났어. 화력 발전은 밤에도 쓸 수 있네.
화력 발전 연구 끝났어. 이제 바람만 믿지 않아도 돼.
{item:은} 석탄 광맥 근처에 두면 편하겠네.
화력 발전기는 연료가 끊기면 멈춰. 계속 넣어 줘야 해.
{item}에 연료 넣을 분류기도 필요하겠네.
이제 석탄을 태워서 전기를 만들 수 있어.
석탄 광산 옆에 화력 발전기를 놓으면 연료 나르기 편하겠네.
화력 발전기에는 활성 흑연이나 수소를 넣어도 돼.
#tech.1413
티타늄 제련 연구 끝났어. 이 행성에도 광맥이 있으면 좋을 텐데.
이제 티타늄 주괴를 만들 수 있어. 쓸 데가 아주 많아.
티타늄 광석만 구해 오면 제련기로 녹일 수 있어.
티타늄은 다른 행성까지 가서 캐 와야 할 수도 있어.
티타늄 광석은 두 개를 녹여야 주괴 하나가 나와.
티타늄은 결정 만드는 데도 들어가.
#tech.1414
{item:은} 제련기에서 만들면 돼.
이제 티타늄 합금을 만들 수 있어.
티타늄 합금을 만들려면 황산도 필요해.
티타늄 합금에는 황산이 들어가. 미리 만들어 둬.
티타늄 합금을 만들려면 강철도 필요해.
티타늄 합금은 티타늄 주괴랑 강철, 황산으로 만들어.
성간 화물 정거장을 지으려면 티타늄 합금이 있어야 해.
#tech.1415
{tech} 연구 끝났어. 이제 {item:을} 만들 수 있겠네.
이제 토대로 바다를 메울 수 있어.
이제 땅이 모자라면 만들어 쓰면 되네.
{item:으로} 바다를 메우려면 토사도 필요해.
토대를 깔면 울퉁불퉁한 땅도 평평해져.
{tech} 연구 끝났어. 토대로 바다를 메우고 지을 수 있어.
토대로 낮은 땅을 메울 때 토사가 들어.
#tech.1416
{tech} 연구를 마쳤어. 핵융합으로 전기를 만들 수 있겠네.
{item:을} 만들 수 있네. 바람 없는 곳에서도 쓰겠어.
핵융합 발전은 밤에도 쓸 수 있겠네.
핵융합 발전을 늘리려면 중수소도 꾸준히 구해야겠네.
{tech} 연구 끝났어. 전력 걱정이 좀 줄겠다.
소형 핵융합 발전소에는 중수소 연료봉을 넣으면 돼.
중수소 연료봉에는 티타늄 합금이랑 초자기장 고리가 들어가.
이제 소형 핵융합 발전소를 지을 수 있어.
#tech.1417
{tech} 연구 끝났어. 더 빠른 제련기를 쓸 수 있어.
{item:을} 쓰면 철 주괴를 더 빨리 만들겠네.
기존 제련기를 {item:으로} 바꿀 수 있겠네.
제련기를 바꾸면 광석을 나르는 벨트도 빨라야겠네.
차원 제련 연구 끝났어. 차원 제련기는 일반 제련기보다 두 배 빨라.
이제 차원 제련기를 지을 수 있어.
제련기가 빨라지면 벨트도 더 빨라야 해.
차원 제련기는 일반 제련기와 같은 시간에 두 배를 녹여.
#tech.1501
이제 햇빛으로 전기를 만들 수 있어.
태양광으로 낮에 발전하면 연료를 아끼겠네.
바람이 없는 행성에서는 태양 전지 패널이 낫겠네.
태양 전지 패널은 햇빛을 받아야 전기가 나와.
{item:을} 행성 둘레에 깔면 밤인 곳에도 전기를 보낼 수 있겠네.
태양 전지 패널을 지을 수 있어. 밤에는 쉬지만.
#tech.1502
이제 빛을 모으는 {item:을} 만들 수 있어.
{tech} 연구 끝났어. 광자 결합기 제조법이 열렸어.
{tech} 연구 끝났어. 솔라세일에 쓸 부품이네.
이제 광자 결합기를 만들 수 있어.
{item} 만드는 데 회로 기판도 필요하네.
광자 결합기는 솔라세일이랑 광선 수신기에 들어가.
광자 결합기까지 됐으니 솔라세일이 가까워졌네.
광자 결합기에는 프리즘이 들어가. 유리도 늘려야겠네.
광자 결합기를 만들려면 회로 기판도 필요해.
#tech.1503
이제 {item:을} 만들 수 있어. 전자기 레일 이젝터로 쏘면 돼.
{tech} 연구 끝났어. 솔라세일을 궤도에 띄울 수 있네.
이제 별 둘레에 솔라세일을 띄울 수 있어.
솔라세일을 쏠 궤도는 스피어 화면에서 확인할 수 있어.
솔라세일은 전자기 레일 이젝터로 쏴.
솔라세일을 계속 쏘려면 그래핀이 많이 들어.
#tech.1504
{tech} 연구를 마쳤어. 솔라세일이 모은 전기도 받겠네.
이제 광선 수신기를 지을 수 있어.
스피어에서 전기를 받을 {item:을} 만들 수 있어.
광선 수신기는 별이 오래 보이는 데 놓는 게 좋아.
이제 스피어에서 만든 전기를 땅에서 받을 수 있어.
광선 수신기 연구 끝났어. 하늘에서 전기가 오는 거네.
광선 수신기 연구 끝났어. 궤도에서 전기를 받는 거야.
솔라세일이 만든 전기도 광선 수신기로 받으면 돼.
#tech.1506
{tech} 연구 끝났어. 반물질을 만들 방법이 생겼네.
이제 반물질을 만들 수 있어.
이제 {item:을} 만들 수 있어. 소형 입자 충돌기에서 나와.
임계 광자를 쪼개면 반물질과 수소가 나와.
반물질은 흰 큐브를 만드는 데도 쓰겠네.
반물질은 광선 수신기에서 나오는 임계 광자로 만들어.
임계 광자를 소형 입자 충돌기에 넣으면 반물질이 나와.
하얀색 큐브를 만들려면 반물질이 필요해.
#tech.1507
흰 큐브를 만들려면 반물질도 필요하네.
{tech} 연구 끝났어. 흰 큐브도 연구소에서 만들면 돼.
흰 큐브 하나에 다른 색 큐브가 다섯 종류나 들어가네.
흰 큐브도 만들 수 있게 됐네.
이제 하얀색 큐브를 만들 수 있어.
하얀색 큐브에는 다른 색 큐브가 다 들어가.
우주 매트릭스 연구 끝났어. 이게 마지막 색이야.
하얀색 큐브에는 다른 다섯 색 큐브와 반물질이 들어가.
하얀색 큐브에는 반물질도 들어가.
하얀색 큐브를 만들려면 재료가 여섯 가지나 필요해.
#tech.1508
미션을 끝냈네. 이제 뭘 할까?
> 내 뒤로 와 [follow] = 그럼 네 뒤를 따라갈게.
> 공장 더 짓자 [goal] = 다음 목표는 동료 창에서 고르면 돼.
> 쉬자 [rest] = 응. 임무도 끝났으니 좀 쉴게.
미션이 끝났네. 공장은 계속 돌아가겠지.
임무는 끝났어. 공장은 더 지어도 돼.
임무 완료야. 다음에 뭘 할지는 우리가 정하면 돼.
임무 완료래. 여기까지 오느라 고생했어.
임무는 다 끝났다는데, 이제 뭐 할래?
> 나 따라와 [follow] = 그래. 뒤에서 따라갈게.
> 공장 더 짓자 [goal] = 동료 창에서 다음에 지을 공장을 정할 수 있어.
> 쉬자 [rest] = 그래. 좀 쉬자.
#tech.1511
이제 전기를 모아 둘 수 있어.
{tech} 연구 끝났어. 남는 전기는 축전지에 모아 두면 돼.
전기가 남을 때 축전지에 모아 두면 모자랄 때 써.
축전지는 전력망에 전기가 남으면 알아서 충전돼.
축전지를 만들 수 있어. 전기를 미리 모아 두면 든든하겠네.
축전지를 쓸 수 있네. 남는 전기부터 모아 두면 좋겠어.
전기를 저장해 놨다가 모자랄 때 꺼내 쓸 수 있겠네.
#tech.1512
이제 {item:으로} 축전지를 충전할 수 있어.
충전한 축전지를 전기가 부족한 행성에 보내면 되겠네.
이제 전기도 축전지에 담아서 실어 나를 수 있어.
다 쓴 축전지는 다시 실어 와서 충전해야 해.
{tech} 연구 끝났어. 축전지에 든 전기를 꺼내 쓸 수도 있어.
{item:은} 화물 정거장 옆에 두면 축전지를 나르기 편하겠네.
이제 에너지 교환기를 지을 수 있어.
충전한 축전지를 화물선으로 보내면 다른 행성에서 꺼내 쓸 수 있겠네.
에너지 교환기는 충전이랑 방전 중에 하나를 정해 쓰는 거야.
#tech.1513
{tech} 연구 끝났어. 용암도 쓸 데가 있네.
{tech} 연구 끝났어. 이제 지열 발전기를 만들 수 있어.
지열 발전기는 용암이 있는 곳에 지을 수 있어.
지열 발전기는 연료가 필요 없어.
이제 지열 발전기를 지을 수 있어.
지열 발전기는 용암이 있는 행성에서 쓸 만하겠네.
용암이 있는 행성이면 지열로 전기를 만들 수 있어.
#tech.1521
{tech} 연구 끝났어. 스피어 뼈대에 쓸 부품이네.
이제 스피어에 들어갈 부품을 만들 수 있어.
{item:은} 로켓에 실어서 보낼 수 있겠네.
{tech} 연구 끝났어. 다이슨 스피어 부품을 만들 수 있네.
스피어 부품에는 프레임 재료, 솔라세일, 프로세서가 들어가.
프레임 재료를 만들려면 탄소 나노튜브가 필요해.
다이슨 스피어 부품은 로켓을 만드는 데 들어가.
#tech.1522
이제 수직 발사대를 만들 수 있어.
{tech} 연구 끝났어. 로켓을 쏠 수 있겠네.
수직 발사대까지 로켓을 나를 벨트도 필요하겠네.
스피어 뼈대는 로켓을 쏴서 지어.
이제 소형 운반 로켓을 만들 수 있어. 부품은 꽤 많이 드네.
이제 로켓을 쏠 수 있어. 여기까지 왔네.
수직 발사대 연구 끝났어. 쏠 때 꽤 시끄럽겠네.
수직 발사대에는 로켓을 계속 넣어 줘야 해.
#tech.1523
{tech} 연구 끝났어. 스피어를 더 높은 위도까지 설계할 수 있어.
{tech} 연구를 한 단계 마쳤어.
스피어를 지을 수 있는 데가 늘었으니 설계를 키워도 되겠네.
스피어를 더 넓게 설계하면 로켓도 더 필요하겠네.
이제 스피어를 더 넓게 지을 수 있어.
이제 적도에서 더 먼 데까지 스피어를 지을 수 있어.
스피어를 지을 수 있는 위도가 더 넓어졌어.
스피어를 별 위아래로 더 뻗을 수 있게 됐어.
#tech.1601
이제 벨트를 깔 수 있어. 좀 공장 같아지겠다.
{tech} 연구가 끝났어. 이제 {item:을} 만들 수 있어.
물건 나르는 건 이제 벨트에 맡기면 돼.
벨트로 광석을 제련기 옆까지 나를 수 있어.
벨트랑 분류기는 방향이 있어. 거꾸로 놓지 않게 봐.
{tech} 연구 끝났어. 벨트랑 분류기를 쓸 수 있네.
#tech.1602
이제 벨트를 나누거나 합치는 {item:을} 만들 수 있어.
분배기를 쓰면 벨트 하나를 여러 개로 나눌 수 있어.
이제 벨트에 갈림길을 만들 수 있어.
{item:으로} 여러 벨트에서 오는 물건을 모을 수도 있어.
{tech} 연구 끝났어. 벨트 갈림길에서 어느 쪽을 우선할지 정할 수 있네.
이제 분배기를 지을 수 있어.
분배기로 벨트 두 개를 하나로 합칠 수도 있어.
분배기는 어느 쪽으로 먼저 보낼지 정할 수 있어.
#tech.1603
벨트가 느려서 물건이 밀리면 고속 컨베이어 벨트로 바꿀 수 있어.
이제 고속 컨베이어 벨트를 깔 수 있어.
광석부터 고속 컨베이어 벨트로 옮기면 좋겠네.
벨트만 빨라도 소용없어. 기계가 느리면 그대로 쌓여.
새 벨트에 맞춰 분류기도 더 빨라야 할지 모르겠네.
고속 컨베이어 벨트는 기본 벨트보다 두 배 빨라.
#tech.1604
{tech} 연구 끝났어. 화물 드론으로 물건을 나를 수 있겠네.
이제 행성 내 화물 정거장을 만들 수 있어.
행성 안에서 멀리 보낼 물건은 화물 정거장에 맡겨도 되겠네.
행성 내 화물 정거장을 지으면 먼 공장에도 재료를 보낼 수 있겠네.
화물 정거장끼리 물건을 주고받으려면 공급과 수요를 정해야겠네.
행성 운송 시스템 연구 끝났어. 벨트로 다 안 이어도 돼.
이제 화물 드론을 쓸 수 있어. 물건이 날아다니겠네.
화물 정거장은 자리를 꽤 차지해. 넓은 데를 봐 둬.
화물 정거장끼리는 벨트 없이도 물건을 주고받아.
화물 드론은 전기로 날아. 화물 정거장에도 전기가 필요해.
#tech.1605
{tech} 연구 끝났어. 다른 행성으로 물건을 보낼 수 있겠네.
이제 성간 화물 정거장을 만들 수 있어.
이제 다른 행성에서도 물건을 받을 수 있어.
모자란 광석은 다른 행성에서 실어 오면 돼.
성간 운송 시스템 연구 끝났어. 이제 공장이 더 커지겠네.
행성 사이를 오갈 화물선도 준비해야겠네.
성간 운송 시스템 연구 끝났어. 다른 행성 것도 가져올 수 있어.
이제 화물선을 띄울 수 있어. 행성 하나로는 부족했지.
행성 사이로 물건을 나르려면 한쪽 성간 화물 정거장에 화물선이 필요해.
#tech.1606
이제 {item:을} 만들어서 가스 행성에 놓을 수 있어.
이제 가스 행성에서도 자원을 모을 수 있어.
궤도 수집기를 띄워 두면 알아서 수소를 모아.
{item:은} 가스 행성 적도에 놓으면 돼.
궤도 수집기가 모은 건 화물선이 가서 실어 와.
{tech} 연구 끝났어. 궤도 수집기로 수소를 모을 수 있어.
궤도 수집기는 가스 행성의 적도에만 띄울 수 있어.
#tech.1607
이제 벨트에 물건을 겹쳐서 실을 수 있어.
벨트 하나에 더 많이 실을 방법이 생겼어.
{tech} 연구 끝났어. 이제 벨트에 {item:을} 연결할 수 있어.
물건을 겹쳐 실으면 벨트를 덜 깔아도 돼.
{item:을} 돌릴 전기도 필요하겠네.
{tech} 연구 끝났어. 자동 중첩기로 물건을 쌓아 보낼 수 있어.
벨트가 꽉 차는 데에 자동 중첩기를 달면 좋아.
#tech.1608
가까운 곳에 물건을 보낼 때 물류 봇을 쓸 수 있겠네.
{tech} 연구가 끝났어. 가방으로 물건을 받을 수 있겠네.
저장고 위에 {item:을} 놓을 수 있어.
{tech} 연구 끝났어. 물류 봇을 쓸 수 있네.
{item:을} 쓰려면 물류 봇도 준비해야겠네.
가까운 곳으로는 물류 봇이 날라다 줄 수 있어.
물류 봇을 설정하면 네 가방까지 배달해 줘.
물류 센터는 상자 위에 올려서 써.
자주 쓰는 건물을 가방에 자동으로 채울 수 있어.
물건이 적으면 화물 정거장 없이 물류 봇으로도 충분해.
#tech.1702
이제 전자기 터빈을 조립할 수 있어.
이제 전자기 터빈을 만들 수 있어.
{item:은} 전기 모터를 만드는 곳 옆에서 조립하면 편하겠다.
전자기 터빈 하나에 전기 모터가 두 개씩 들어가네.
{tech} 연구 끝났어. 전자기 터빈을 만들 수 있네.
전자기 터빈에는 전기 모터가 들어가.
전자기 터빈을 만들려면 자기 코일도 필요해.
전자기 터빈은 나중에 초자기장 고리에 들어가.
#tech.1704
{tech} 연구가 끝났어. 먼 별까지 가기 편하겠네.
이제 워프에 쓸 {item:을} 만들 수 있어.
{item:은} 화물선에도 쓸 수 있겠네.
우주 워퍼는 돌아올 때 쓸 것도 남겨 둬.
{tech} 연구 끝났어. 우주 워퍼를 만들 수 있겠네.
이제 우주 워퍼를 만들 수 있어.
화물선도 우주 워퍼가 있어야 다른 별까지 빨리 가.
우주 워퍼는 중력 렌즈로 만들어.
#tech.1705
이제 초록색 큐브 차례야. 재료가 꽤 많이 들겠네.
초록 큐브를 만들려면 양자 칩이 필요해.
{tech} 연구 끝났어. 초록 큐브도 만들 수 있겠네.
초록 큐브에 쓸 중력 렌즈도 챙겨야겠네.
{item:으로} 우주 워퍼도 만들 수 있겠네.
초록색 큐브를 만들 수 있어. 중력 렌즈도 들어가네.
초록색 큐브에는 양자 칩이 들어가.
초록색 큐브를 만들려면 중력 렌즈도 필요해.
초록색 큐브 하나면 우주 워퍼가 여덟 개 나와.
#tech.1711
이제 전자기 터빈으로 {item:을} 만들 수 있어.
{item:은} 전자기 터빈 공장 옆에서 조립하면 편하겠다.
{item:은} 벨트 속도를 더 높일 때도 쓰겠네.
{item} 하나에 전자기 터빈이 두 개씩 들어가네.
{tech} 연구 끝났어. 초자기장 고리를 만들 수 있네.
초자기장 고리에는 자석이 들어가.
이제 초자기장 고리를 만들 수 있어.
초자기장 고리에는 전자기 터빈이 들어가.
중수소 연료봉을 만들려면 초자기장 고리가 필요해.
#tech.1712
{tech} 연구 끝났어. 전기를 넓게 공급할 {item:을} 만들 수 있어.
위성 변전소는 전기가 닿는 범위가 아주 넓어.
위성 변전소로 바꾸면 테슬라 타워를 덜 세워도 돼.
이제 위성 변전소를 지을 수 있어.
{item:을} 세우면 전력망을 멀리까지 잇기 편하겠네.
{tech} 연구 끝났어. 위성 변전소를 쓸 수 있네.
위성 변전소는 공장 한가운데 두는 게 좋아.
#tech.1801
이제 포탑을 지을 수 있어. 안 쓰면 더 좋고.
이제 {item:을} 만들 수 있어. 탄약도 챙겨야겠네.
이제 가우스 포탑으로 공장을 지킬 수 있겠네.
포탑 자리는 사거리를 보고 잡는 게 좋겠어.
가우스 포탑에는 탄약을 넣어 줘야 해.
{tech} 연구 끝났어. 가우스 포탑도 지을 수 있어.
#tech.empty
연구 목록이 비었네.
> 목록 볼게 [tech] = 연구 화면 열었어. 골라 봐.
> 네가 골라 [pick] = 다음 연구를 골라 뒀어.
다음에 뭘 연구할까?
> 내가 고를게 [tech] = 연구 화면에서 다음 기술을 고르면 돼.
> 네가 골라 봐 [pick] = 알았어. 지금 할 만한 걸로 고를게.
> 좀 이따 [later] = 그래. 당분간 다음 연구는 묻지 않을게.
연구가 멈췄어. 다음 걸 정해 줘.
> 목록 열어 줘 [tech] = 연구 화면에서 차례대로 추가할 수 있어.
> 맡길게 [pick] = 그럼 다음 연구는 내가 정할게.
지금은 연구하는 게 없어.
지금 연구 목록이 비었어. 급한 건 없어.
연구 목록이 비었어. 뭘 연구할까?
> 연구 보자 [tech] = 연구할 기술을 고를 수 있게 연구 화면을 열었어.
> 네가 정해 [pick] = 응. 다음 연구를 골랐어.
> 아직은 놔둬 [later] = 그래. 당분간 연구 얘긴 안 할게.
지금 연구 중인 기술이 없어. 연구 목록도 비었어.
#tech.changed
연구를 {tech:으로} 바꿨네. 알았어.
{tech}부터 하는구나. 그것도 괜찮아.
연구 순서가 바뀌었네. 지금은 {tech:이야}.
이번엔 {tech} 연구네.
{tech:이} 먼저면 필요한 큐브가 달라질 수도 있어.
{tech} 연구가 먼저네. 순서가 바뀐 걸 확인했어.
지금 진행하는 연구는 {tech:이야}. 계획이 바뀌었네.
{tech} 쪽으로 연구 순서가 바뀌었구나.
연구 목록 맨 앞에 {tech:이} 왔네.
연구가 {tech:으로} 바뀌었네. 필요한 재료도 달라질 수 있겠어.
다른 연구부터 하게 됐네. 지금은 {tech:이야}.
{tech:이} 먼저라니, 예상한 순서랑 다르네.
#tech.wait
연구가 더디네. {item:이} 모자란가 봐.
연구에 쓸 {item:이} 모자란 것 같아.
연구용 {item} 공급이 늦나 봐.
연구에 쓸 {item:이} 모자라 보여. 연구나 생산 목표를 볼까?
> 목표 볼게 [goal] = 동료 창에서 생산 목표를 확인할 수 있어.
> 기술을 볼게 [tech] = 연구 화면에서 필요한 재료를 확인할 수 있어.
> 나중에 [later] = 응. {item} 얘기는 나중에 할게.
연구를 하려면 {item}부터 있어야 해.
{item} 만드는 공장은 잘 돌아가?
> 잘 돌아가 = 그럼 연구에 쓸 {item:을} 옮기는 쪽이 문제일 수도 있겠네.
> 아직 안 지었어 = {item} 공장은 아직 없구나.
> 목표로 잡자 [goal] = 동료 창에서 생산 목표를 고를 수 있어.
연구 재료 중에 {item:이} 부족해 보여.
연구에 필요한 {item:이} 제때 안 들어오나 봐.
연구가 더디네. {item:이} 모자란 것 같아.
> 좀 줄게 [give] = 고마워. 기다리던 {item:을} 받을게.
> 기술을 볼게 [tech] = 연구 재료를 볼 수 있게 연구 화면을 열었어.
> 다음에 볼게 [later] = 알았어. {item} 얘기는 당분간 미룰게.
연구하려면 {item:이} 더 필요한 것 같아.
#cube.6001
첫 파란색 큐브가 나왔어.
전자기 매트릭스가 나왔어. 파란색 큐브 말이야.
파란색 큐브가 나오기 시작했어. 이제 연구할 수 있겠네.
파란색 큐브가 나왔어. 연구소에 쓸 게 생겼네.
파란색 큐브 생산을 시작했네.
파란색 큐브가 나왔어. 자기 코일이랑 회로 기판을 쓴 보람이 있네.
파란색 큐브가 생산됐어. 연구소가 바빠지겠네.
#cube.6002
첫 빨간색 큐브가 나왔어.
빨간색 큐브도 나오니까 연구할 게 늘겠네.
빨간색 큐브에 수소가 들어갔다는데 티가 안 나네.
빨간색 큐브가 나왔네. 수소도 큐브에 들어가는구나.
에너지 매트릭스가 나왔어. 빨간색 큐브 말이야.
빨간색 큐브를 만들었어. 수소 쓸 데가 생겼네.
빨간색 큐브가 나왔네. 이제 활성 흑연도 연구에 들어가.
#cube.6003
첫 노란색 큐브가 나왔어. 꽤 왔네.
노란색 큐브가 나왔네. 다이아몬드가 들어간 큐브야.
노란색 큐브가 나왔네. 티타늄 결정이 들어간 거야.
노란색 큐브가 나왔어. 티타늄을 쓴 보람이 있네.
구조 매트릭스가 나왔어. 노란색 큐브 말이야.
노란색 큐브가 나왔어. 다이아몬드가 연구 재료가 됐네.
노란색 큐브 생산을 확인했어. 티타늄 결정이 계속 필요하겠어.
#cube.6004
첫 보라색 큐브가 나왔어. 슬슬 복잡해지지.
정보 매트릭스가 나왔어. 보라색 큐브 말이야.
보라색 큐브는 하나 만드는 데 부품이 꽤 들어가.
보라색 큐브가 나오기 시작했어. 프로세서 아껴 써야겠다.
보라색 큐브가 나왔네. 입자 광대역도 들어간 거야.
정보 매트릭스가 나왔어. 프로세서가 꽤 들었지.
보라색 큐브가 나왔네. 프로세서 쓰는 데가 또 늘었어.
보라색 큐브를 만들었어. 입자 광대역까지 들어가니 손이 많이 가네.
#cube.6005
첫 초록색 큐브네. 재료를 모은 보람이 있네.
중력 매트릭스가 나왔어. 초록색 큐브 말이야.
초록색 큐브로는 우주 워퍼도 만들 수 있어.
초록색 큐브가 나오기 시작했어. 여기까지 꽤 걸렸네.
초록색 큐브가 나왔네. 중력 렌즈를 쓴 보람이 있어.
초록색 큐브 생산을 봤어. 양자 칩이 계속 필요하겠네.
초록색 큐브가 나왔어. 중력 렌즈도 연구에 쓰는구나.
#cube.6006
하얀 큐브가 생산됐어.
하얀색 큐브가 나왔어. 여기까지 볼 줄은 몰랐네.
드디어 하얀색 큐브네.
하얀색 큐브 하나에 다섯 색이 다 들어 있어.
첫 하얀색 큐브야. 이게 마지막 색이야.
우주 매트릭스가 나왔어. 하얀색 큐브 말이야.
하얀색 큐브까지 나왔어. 다섯 색을 모은 보람이 있네.
하얀색 큐브를 만들었어. 이제 반물질도 연구에 들어가네.
#first.power
{item} 하나 섰네. 공장은 전기부터지.
첫 {item:이네}. 이제 시작이네.
첫 {item:이야}. 멀리서도 보여?
> 보여 = 멀리서도 {item:이} 보이는구나.
> 안 보여 = 더 많이 지으면 보이겠지.
{item:이} 생겼네. 전력 설비는 이게 처음이야.
{item} 놓은 거 봤어. 전기는 넉넉할수록 좋아.
{item:이} 섰어. 전력 설비로는 처음 보네.
#first.belt
첫 벨트가 깔렸네. 이제 좀 공장 같다.
이 벨트는 어디까지 이을 거야?
> 바로 옆까지 = 가까우면 벨트도 덜 들겠네.
> 저 멀리 = 벨트를 넉넉히 챙겨야겠네.
첫 벨트네. 이제 들고 나를 일이 줄겠다.
이제 물건이 벨트 타고 알아서 다니겠네.
벨트가 생겼으니 기계끼리 이을 수 있겠네.
컨베이어 벨트가 생겼네. 물건 나를 길이 하나 뚫렸어.
#first.sorter
첫 분류기네. 작아서 못 볼 뻔했어.
첫 분류기야. 벨트에서 물건을 집어 기계에 넣을 수 있어.
분류기는 방향이 있어. 화살표를 잘 봐.
저 분류기로 뭘 옮길 거야?
> 원료 = 기계에 넣을 거구나.
> 부품 = 다음 기계로 보내는 거네.
분류기가 있으면 손으로 넣고 뺄 일이 없어.
첫 분류기가 생겼네. 물건 옮길 손이 하나 늘었어.
#first.smelter
첫 제련기네. 이제 광석을 녹일 수 있어.
제련기가 생겼네. 뭐부터 녹일 거야?
> 철부터 = 그래. 철은 어디에나 들어가.
> 구리부터 = 코일이랑 기판에 쓰겠네.
> 다른 거야 = 뭐가 나올지 궁금하네.
제련기가 생겼으니 손으로 녹이는 건 그만해도 되겠다.
첫 제련기야. 제조법을 고르고 원료랑 전기를 대면 돼.
제련기가 생겼어. 이제 광석을 구울 데가 있네.
제련기가 섰어. 광석은 벨트로 들여오면 편하겠다.
#first.assembler
첫 {item:이네}. 이제 손으로 안 만들어도 되겠다.
{item:으로} 뭐부터 만들 거야?
> 부품부터 = 그래. 손이 좀 편해지겠네.
> 건물 = 공장이 공장을 짓는 셈이네.
{item:이} 생겼으니 기계가 할 일이 늘겠네.
{item:은} 재료가 끊기면 멈춰. 벨트로 이으면 편해.
첫 {item:이야}. 다 만든 걸 빼낼 분류기도 달아야 해.
첫 {item:이네}. 제조법부터 정해야겠어.
#first.chem
첫 화학 정제소네. 덩치가 꽤 커.
{item:이} 들어섰구나.
이제 플라스틱 같은 걸 만들 수 있겠네.
{item}에 뭐부터 넣을 거야?
> 정제유 = 정제유부터 쓰면 원유 정제소가 가까울수록 좋겠네.
> 물부터 = 물부터 넣을 거면 액체 펌프가 가까울수록 편하겠네.
화학 정제소가 생겼어. 이제부터 재료가 좀 까다로워.
화학 정제소 옆에는 저장 탱크가 있으면 편해.
화학 정제소엔 뭐부터 넣을 거야?
> 정제유 = 정제유를 쓰려면 원유 정제소가 가까울수록 좋겠네.
> 물부터 = 그럼 액체 펌프부터 놓아야겠네.
#first.lab
첫 매트릭스 연구소네. 큐브를 써서 연구할 수 있겠어.
연구소가 생겼으니 큐브를 만들어야겠네.
첫 연구소네. 위로 더 쌓을 거야?
> 일단 한 층 = 그래. 나중에 더 쌓아도 돼.
> 끝까지 올릴래 = 그럼 멀리서도 보이겠네.
연구소는 연구도 하고 큐브도 만들어.
연구소는 밤에 보면 꽤 예뻐.
연구소가 섰네. 큐브를 만들 수도 있고 쓸 수도 있어.
#first.station
첫 화물 정거장이네. 화물 드론을 쓸 수 있겠어.
화물 정거장이 생겼네. 다른 공장까지 벨트를 덜 깔아도 되겠어.
화물 정거장에 뭐부터 넣을 거야?
> 광석부터 = 광석이면 제련기까지 나르겠네.
> 부품부터 = 부품은 여러 공장에 나눠 보내기 좋겠네.
화물 정거장끼리 물건을 주고받으려면 양쪽에 하나씩 있어야 해.
화물 정거장에 화물 드론 넣는 것도 잊지 마.
화물 정거장이 생겼으니 긴 벨트는 좀 줄겠네.
#first.turret
첫 포탑이네. 쓸 일 없으면 좋겠다.
포탑을 놨네. 이제 좀 든든하겠다.
포탑 세운 쪽부터 지킬 거야?
> 여기부터 = 그래. 하나씩 늘려 가면 되지.
> 일단 시험 중 = 어디까지 닿나 보는 거구나.
포탑이 있으면 적이 와도 시간은 벌겠네.
포탑이 생겼네. 다크 포그가 오더라도 길목은 지킬 수 있겠어.
첫 {item:이네}. 사거리 안에 설비를 두면 좋겠다.
#first.storage
첫 {item:이네}. 가득 채우려면 한참 걸리겠어.
물건을 모아 둘 {item:이} 생겼네.
이제 가방 말고도 물건 둘 데가 있네.
{item}에 뭐 넣을지 정했어?
> 정했어 = 그럼 벨트만 이으면 되겠네.
> 남는 거 아무거나 = 그럼 금방 꽉 차겠네.
{item:은} 벨트랑 이으면 물건을 모아 두기 편해.
첫 {item:이네}. 가방 말고도 물건 둘 데가 생겼어.
#first.miner
첫 {item:이네}. 원료를 모을 수 있겠어.
이제 원료는 기계가 캐 주겠네.
{item:이} 돌아가려면 전력망에 연결돼야 해.
{item:이} 생겼으니 벨트도 이어야겠네.
{item}에서 나온 건 바로 쓸 거야?
> 바로 써 = 그럼 바로 옆에 기계를 놓으면 되겠네.
> 모아 둘래 = 모아 두려면 저장할 자리도 필요하겠네.
첫 {item:이} 섰네. 자원을 직접 캐는 수고가 줄겠어.
#first.launcher
첫 {item:이네}. 하늘 볼 일이 생겼어.
첫 {item:이} 섰네. 발사 준비가 하나 끝났어.
{item:은} 전기를 많이 먹어. 발전소도 늘려야겠네.
드디어 {item:이} 생겼네. 여기까지 왔구나.
{item} 다 지었네. 얼른 쏘는 거 보고 싶다.
{item:이} 생겼어. 발사할 물건을 나를 길도 있어야겠네.
#first.stellar
성간 화물 정거장이 생겼네. 다른 행성과 물건을 주고받을 수 있어.
성간 화물 정거장으로 뭘 나를 거야?
> 광석이야 = 그럼 다른 행성 광맥도 쓸 수 있겠네.
> 필요할 때 정해 = 그래. 천천히 정해.
행성 사이에 물건을 보내려면 어느 한쪽에는 화물선이 있어야 해.
첫 성간 화물 정거장이네. 다른 행성에 있는 광석도 실어 올 수 있겠어.
성간 화물 정거장은 충전할 때 전기를 많이 써.
성간 화물 정거장이 섰네. 화물선이 드나들 자리야.
성간 화물 정거장이 생겼어. 다른 행성에 있는 광석도 받을 수 있겠네.
#first.ship
화물선이 있으면 다른 행성까지 물건을 보낼 수 있어.
{item:이} 나왔어. 뭐부터 실을래?
> 티타늄 = 티타늄은 다른 행성에서 실어 올 만하지.
> 규소 = 규소를 가져오면 칩 만들 때 쓰겠네.
> 아직 미정 = 실을 물건보다 화물선부터 준비했구나.
화물선이 나왔네. 물건 실으러 직접 날아갈 일이 줄겠어.
첫 화물선이 나왔어.
화물선이 다 됐어. 뭐부터 실을래?
> 티타늄 = 티타늄이면 멀리서 가져올 만하지.
> 규소 = 규소는 칩 만드는 데 쓰겠네.
> 아직 미정 = 그래. 화물선부터 있으면 됐지.
화물선은 화물 드론보다 훨씬 멀리 가.
화물선은 성간 화물 정거장에 넣어 주면 돼.
#first.sail
솔라세일을 어느 궤도로 쏠지 정했어?
> 설계 보자 [sphere] = 스피어 설계 화면에서 궤도를 만들 수 있어.
> 정해 뒀어 = 솔라세일을 보낼 궤도는 정해 뒀구나.
솔라세일이 나왔어. 전자기 레일 이젝터에 넣으면 돼.
궤도를 도는 솔라세일은 수명이 다하면 사라져.
첫 솔라세일이 나왔어. 별 둘레에 띄우는 거야.
솔라세일은 생각보다 얇네. 잘 날겠다.
솔라세일이 나왔어. 쏘기 전에 궤도부터 정해야겠네.
#first.rocket
로켓을 만들었네. 스피어 뼈대를 올릴 때 쓰겠어.
로켓이 나왔네. 발사대까지 벨트는 이었어?
> 이었어 = 발사대에 로켓이 들어갈 길은 있는 거네.
> 아직 안 이었어 = 그럼 벨트부터 이어야겠네.
드디어 로켓이네. 재료 모으느라 고생했어.
첫 로켓이 나왔어. 이제 진짜 시작이네.
첫 로켓이 준비됐어. 이제 쏠 차례네.
첫 소형 운반 로켓이네. 수직 발사대에서 쏘는 거야.
로켓을 쏘면 스피어 뼈대가 지어져.
소형 운반 로켓이 나왔어. 수직 발사대까지 갈 길도 있어야겠네.
#first.ray
이제 스피어가 만든 전기를 받을 수 있어.
광선 수신기는 별이 오래 보이는 곳이 유리해.
광선 수신기로 나중에 임계 광자도 만들 수 있어.
첫 광선 수신기네. 하늘에서 전기가 오는 거야.
광선 수신기가 생겼네. 하늘만 보고 있어도 일하는 거야.
첫 광선 수신기네. 솔라세일이 만든 전기도 받을 수 있어.
#count
{planet}에 지은 건물이 벨트까지 합쳐 {n}개가 됐어.
건물이 {n}개라니. 많이도 지었네.
건물이 {n}개면 하나 찾는 것도 일이겠네.
벌써 건물 {n}개야. 벨트도 같이 셌어.
이 행성에 건물이 {n}개나 있어.
{planet} 건물이 {n}개나 되네.
#count.100
{planet}에 건물이 100개나 생겼어. 벨트도 포함해서.
이 행성의 건물 수가 세 자릿수가 됐어.
건물이 백 개까지 늘었네. 벨트까지 다 세서.
{planet}에 건물이 벌써 백 개나 있네.
건물 백 개네. 이제 시작이지.
건물 100개면 전기도 꽤 쓰겠네.
건물이 벌써 100개야. 아직은 셀 만하네.
{planet} 건물 수가 세 자리가 됐네.
건물이 백 개 됐어.
#count.500
이 행성에 건물이 500개네. 천 개까지 절반 왔어.
건물이 오백 개네. 이제 제법 공장 같아.
{planet} 건물이 오백 개에 도달했어.
건물이 오백 개라니. 난 하나씩은 못 세겠다.
건물이 오백 개야. 천 개까지 반 왔네.
이 행성에만 건물이 오백 개야. 꽤 빽빽하네.
#count.1000
이 행성에만 건물이 천 개야.
이 행성에 지은 건물이 벌써 네 자릿수야.
건물이 천 개쯤 되니까 길 찾기도 일이네.
{planet}에 벨트까지 합쳐 건물이 1,000개야.
벌써 건물 천 개네. 언제 이만큼 지었지.
건물이 1,000개네. 우주에서도 보이겠다.
하나씩 짓던 건물이 어느새 천 개가 됐네.
{planet} 건물이 천 개야. 땅이 넓긴 하네.
#count.2500
{planet}에 건물이 2,500개야. 벨트도 같이 셌어.
건물이 이천오백 개면 고칠 데 찾는 것도 일이겠어.
{planet}에 건물이 2,500개야.
건물이 2,500개라니. 재료도 엄청 들었겠네.
건물 이천오백 개네. 천 개일 때가 엊그제 같은데.
건물이 이천오백 개야. 빈 땅 찾기가 점점 어렵겠다.
#count.5000
건물이 5,000개야. 지도에 빈 데가 얼마나 남았을지 궁금하네.
이 행성의 건물이 5,000개네. 만 개까지 절반 왔어.
{planet} 하나에 건물이 오천 개야.
건물이 오천 개면 한 번씩 보기만 해도 한참이야.
건물이 벌써 5,000개야. 처음 지은 거 기억나?
> 기억나 = 아직도 첫 공사가 생각나는구나.
> 잊어버렸어 = 건물이 오천 개나 되면 첫 건물은 잊을 만하지.
건물 오천 개면 공장이 아니라 도시네.
건물이 오천 개야. 맨 먼저 지은 거 기억나?
> 기억나 = 첫 건물까지 기억하는구나. 난 벌써 헷갈려.
> 잊어버렸어 = 오천 개나 되면 그럴 만하지.
#count.10000
이 행성에만 건물이 만 개야.
이 행성의 건물 수가 다섯 자릿수가 됐어.
건물이 만 개야. 하나씩 세려면 하루도 짧겠네.
건물이 만 개쯤 되면 지도 없이는 길 잃겠네.
{planet}에 건물이 1만 개야. 벨트까지 다 세서.
건물 만 개라니. 여기까지 지을 줄은 몰랐네.
건물이 만 개야. 세는 건 포기했어.
#count.20000
건물이 2만 개네. 하늘에서 보면 땅보다 공장이 먼저 보이겠어.
건물이 이만 개야. 땅이 넓긴 하다.
건물이 이만 개면 하나쯤 잃어버려도 모르겠네.
{planet}에 벨트까지 합쳐 건물이 2만 개야.
건물이 2만 개야. 이제 땅보다 건물이 더 많이 보이네.
건물이 만 개쯤에서 멈출 줄 알았는데 이만 개네.
{planet} 건물이 이만 개야.
#rate
{item} 생산량이 분당 {n}개에 도달했어.
{item:이} 1분 사이에 {n}개 이상 나왔어.
{item} 생산량이 분당 {n}개를 찍었네.
지난 1분 동안 {item:을} 적어도 {n}개 만들었어.
{item} 분당 생산량이 {n}개까지 올라왔어.
1분 동안 만든 {item:이} {n}개는 되네.
{item} 생산이 분당 {n}개에 이르렀네. 많이 늘었어.
#hours
게임 시간으로 {n}시간 지났네.
게임을 시작하고 {n}시간을 보냈네.
게임 시간으로 벌써 {n}시간이야.
이 공장 짓는 게임을 시작한 지 {n}시간쯤 됐어.
{n}시간이나 지났네. 물 한잔 마시고 와.
{n}시간 됐어. 벌써 그렇게 지났네.
벌써 {n}시간째네. 가끔은 좀 쉬어.
#hours.1
시작한 지 벌써 한 시간이야.
한 시간 지났네. 시작치곤 괜찮아.
시작한 지 한 시간 됐네. 금방 갔어.
게임을 시작한 지 한 시간 됐어. 벌써 한 시간이네.
첫 한 시간이 지났어. 시간은 잘 가네.
한 시간 됐네. 처음엔 뭘 했는지도 가물가물해.
#hours.3
세 시간 지났네. 금방이야.
벌써 세 시간이나 됐네.
처음 세 시간은 어떻게 갔는지도 모르겠네.
세 시간이면 영화 한 편 보고도 남네.
게임 안에선 벌써 세 시간이 지났네.
시작한 지 세 시간이야. 시간만 보면 짧지가 않네.
#hours.5
다섯 시간 됐어. 아직 할 일 많아?
> 좀 남았어 = 무리하지 마. 공장은 어디 안 가.
> 거의 끝났어 = 그럼 조금만 더 하자.
벌써 다섯 시간 지났어. 시간 참 빠르네.
게임 시간으로 벌써 다섯 시간이야.
게임 시간으로 다섯 시간이면 300분이네.
다섯 시간째야. 좀 쉬었다 할래?
> 쉬자 [rest] = 그래. 나도 쉴게.
> 더 할래 = 그래. 계속하자.
하나만 더, 하나만 더 하다 보니 다섯 시간이네.
#hours.10
어느새 열 시간이 지났어.
벌써 열 시간이야. 뭐가 제일 기억나?
> 첫 공장 = 기계 몇 대 안 되던 때네.
> 첫 비행 = 우주는 처음 나갈 때가 제일 떨리지.
열 시간이면 하루의 거의 반이네.
게임 안에서 열 시간이 흘렀어. 생각보다 빠르네.
열 시간이면 큰 공장 하나는 짓고도 남지.
열 시간이나 지났네. 시간도 두 자리야.
#hours.20
스무 시간 됐네. 네 시간만 더 하면 꼬박 하루야.
스무 시간 됐어. 처음으로 돌아가면 뭐부터 할 거야?
> 전기부터 = 그래. 전기는 늘 모자라니까.
> 땅부터 볼래 = 그래. 자리를 잘 잡아야 나중에 편하지.
시간 참 잘 가네. 벌써 스무 시간이야.
게임 시간으로 스무 시간이야. 한 시간씩 세기도 어렵네.
게임을 시작한 지 스무 시간이야. 첫 한 시간은 금방 갔는데.
시작한 지 스무 시간이야. 하루에서 네 시간 모자라네.
#hours.30
게임 시작한 지 서른 시간이네. 처음에 뭐 지었는지 기억나?
> 아직 기억해 = 서른 시간 전이 꽤 또렷하네.
> 가물가물해 = 서른 시간 전이면 처음 지은 게 기억 안 날 만해.
서른 시간 됐어. 하루하고도 여섯 시간이네.
게임 시작하고 서른 시간 지났어.
서른 시간쯤 되면 첫날 일이 좀 멀게 느껴지지.
벌써 서른 시간이야. 오래 했네.
벌써 게임 시간으로 서른 시간이 지났어.
30시간째야. 처음에 뭐 지었는지 기억나?
> 아직 기억해 = 처음 지은 건물이 아직 기억나는구나.
> 가물가물해 = 서른 시간 전의 공사는 가물가물할 만하지.
#hours.50
50시간이네. 오래도 했다.
쉰 시간 됐어. 이틀이 지나고 두 시간 더 흘렀네.
쉰 시간이네. 백 시간까지 반 왔어.
게임에서 보낸 쉰 시간 중에 뭐가 제일 재밌었어?
> 공장 짓기 = 나도 공장 짓는 게 좋아. 나란히 놓으면 기분 좋지.
> 돌아다니기 = 구경할 데가 많긴 하지.
게임 시간으로 벌써 50시간을 채웠네.
쉰 시간이 지났어. 이틀하고도 두 시간이네.
#hours.100
백 시간이야. 숫자가 좀 낯서네.
백 시간이면 나흘하고도 네 시간이야.
백 시간이네. 어디가 제일 기억에 남아?
> 시작한 곳 = 거기서 다 시작했지.
> 여기저기 많아 = 백 시간이면 그럴 만하지.
게임 안에서 백 시간이나 흘렀어. 이젠 달력도 필요하겠네.
백 시간을 분으로 세면 육천 분이야. 많이도 했네.
백 시간이나 됐어. 한 시간씩 세던 때가 있었는데.
#sphere.node
스피어 첫 노드가 생겼어.
첫 노드가 올라갔어. 스피어 뼈대가 이어질 자리야.
별 옆에 스피어 첫 노드가 생겼네. 아직은 작은 점 같겠다.
스피어에 노드가 생겼네. 첫 노드라 그런가, 눈에 띄네.
로켓이 스피어 첫 노드를 지었어. 이제 진짜 시작이네.
스피어 첫 노드가 섰어. 뼈대를 이을 곳이 생겼네.
#sphere.1
스피어가 1%까지 올라갔어. 멀리선 아직 잘 안 보이겠네.
스피어가 1% 지어졌어. 갈 길이 머네.
스피어가 이제 1%야. 0은 벗어났네.
스피어가 이제 1%쯤 됐어. 갈 길이 머네.
스피어 진행률 1%야. 백 칸 중에 한 칸이네.
스피어가 드디어 1%까지 왔어. 이제 숫자로 보이네.
#sphere.10
스피어가 10분의 1 지어졌어.
스피어를 10% 지었어. 이제 90% 남았네.
스피어가 드디어 두 자릿수야. 10%.
스피어 10%까지 지었어.
스피어 10%야. 이대로만 가면 되겠지.
다이슨 스피어가 두 자릿수네. 10%까지 왔어.
#sphere.25
스피어 4분의 1 됐어. 슬슬 모양이 나네.
스피어 25%야. 이만큼 더 하면 반이네.
스피어가 25%야. 하늘 한번 올려다봐.
스피어 25%까지 지었어.
스피어가 4분의 1이야. 아직 빈 데가 훨씬 많네.
설계한 스피어가 4분의 1 찼어. 25%야.
#sphere.50
스피어는 이제 절반까지 지었어.
스피어 절반이야. 지금까지 한 만큼만 더 하면 돼.
스피어 절반 채웠어. 돌아보니 꽤 멀리 왔네.
스피어 50%야. 설계 한번 볼래?
> 열어 줘 [sphere] = 스피어 설계 창에 지은 부분이랑 빈 부분이 보여.
> 땅에서 볼래 = 별이 보일 때 스피어도 눈에 띄면 좋겠네.
스피어를 절반 지었어. 남은 절반도 꽤 크네.
스피어가 반쯤 됐어. 설계한 양으로 보면 50%야.
#sphere.75
스피어는 이제 4분의 1 남았어.
스피어 75%야. 이제 남은 걸 세는 게 빠르겠네.
스피어 75%. 끝이 가까워졌어.
스피어를 75% 지었어. 절반을 채웠을 때보다 꽤 커 보이겠네.
스피어가 75%야. 우주에서 보면 꽤 볼 만하겠다.
스피어가 4분의 3이나 완성됐어.
#sphere.90
스피어는 이제 10%만 더 지으면 돼.
스피어 90%야. 끝이 보인다.
스피어 90%야. 원래 마지막이 제일 길지.
스피어가 90%까지 왔네.
스피어 90%야. 이제 빈 데가 오히려 눈에 띄네.
스피어 진행률이 90%야. 남은 몫은 열에 하나쯤이네.
#sphere.100
설계한 다이슨 스피어를 100% 지었어.
스피어를 설계대로 다 지었어.
스피어를 설계대로 다 지었네. 다음엔 뭘 할까?
> 목표 정하자 [goal] = 동료 창에서 스피어 다음 목표를 정할 수 있어.
> 설계 볼래 [sphere] = 스피어 설계 창에서 완성된 모습을 볼 수 있어.
> 쉬어 [rest] = 그럼 쉬고 있을게.
스피어 100%야. 더 올라갈 숫자가 없네.
스피어를 마지막까지 다 채웠어.
스피어 완성이야. 수고했어.
스피어를 다 지었어. 이제 뭐 하지?
> 목표 정하자 [goal] = 동료 창에서 새로 맡길 일을 정하면 돼.
> 스피어 볼래 [sphere] = 다 지은 스피어를 설계 창에 띄웠어.
> 쉬어 [rest] = 그래. 좀 쉴게.
설계한 만큼 스피어를 다 채웠어. 100%가 떴네.
#order.sphere
다이슨 스피어네. 오래 걸릴 거야. 시작할게.
스피어 완성할 때까지 할게. 알았어.
스피어 공사네. 하나씩 차근차근 준비할게.
별을 둘러쌀 스피어를 짓는 거네. 알았어.
다이슨 스피어 짓는 건 내가 맡을게.
이번 목표는 다이슨 스피어네. 오래 걸려도 해 볼게.
스피어 건설을 맡았어. 준비할 게 꽤 많겠네.
#order.factory
{item} 공장 목표를 확인했어. 준비할게.
{item} 만드는 공장을 지을게.
공장 건설을 맡겼구나. 계획을 확인했어.
{item:이} 더 필요하구나. 공장부터 지을게.
{item} 생산을 맡았어. 공장 지을 곳부터 봐야겠네.
이번엔 {item} 만드는 공장이네. 준비해 볼게.
내 목표를 {item} 공장 건설로 바꿨어.
#order.research
연구 목표 확인했어. 바로 시작할게.
{tech} 연구 말이지. 알겠어.
이번 연구 목표는 {tech:이야}.
{tech} 연구를 맡을게.
연구 목표를 확인했어. 먼저 필요한 기술부터 볼게.
이번에 맡은 연구는 {tech:이야}. 필요한 걸 확인해 볼게.
{tech} 연구를 목표로 잡았어.
연구를 맡았으니 필요한 재료부터 살펴볼게.
#order.supply
{item} {n}개 모으는 일이네.
{item} {n}개. 알겠어.
{item:은} 네 가방에 들어갈 자리가 있어야 건넬 수 있어.
{item:은} 한꺼번에 다 못 옮기면 나눠서 건넬게.
{item} {n}개를 건네려면 같은 행성에 있어야 해.
이번엔 {item} {n}개를 모으면 되는구나.
{item} {n}개를 구해 오는 일은 내가 맡을게.
#order.done.sphere
스피어 다 지었어. 다음은 뭐 할까?
> 다른 일 맡길게 [goal] = 동료 창에서 내 다음 목표를 정할 수 있어.
> 설계부터 볼래 [sphere] = 스피어 설계 화면을 열었어. 완성된 모습이 보일 거야.
스피어 목표 끝났어. 좀 쉴게.
부탁한 스피어 다 지었어.
스피어 공사는 여기까지야. 다 됐어.
스피어를 마지막 조각까지 다 채웠네.
설계했던 스피어가 그대로 다 올라갔어.
{me:이야}. 스피어 공사를 다 마쳤어.
스피어 다 지었어. 어떻게 됐는지 볼래?
> 설계 열어 줘 [sphere] = 스피어 설계 화면에 완성된 모습이 나와.
> 직접 볼래 = 그래. 별 쪽을 올려다보면 돼.
스피어 일 끝났어. 너한테 갈까?
> 잠깐 와 줘 [come] = 그래. 지금 갈게.
> 뒤따라와 [follow] = 그래. 이제 네 뒤를 따라갈게.
> 일 더 있어 [goal] = 동료 창에서 스피어 다음에 할 일을 정하면 돼.
스피어 설계를 빈칸 없이 다 채웠어.
맡은 스피어 공사가 끝났어. 로켓도 많이 들었네.
#order.done.factory
공장 다 됐어. 직접 둘러봐도 돼.
부탁한 공장 다 지었어. 더 지을 거 있어?
> 다음 목표 보자 [goal] = 동료 창에서 다음에 만들 물건을 정할 수 있어.
> 여기까지 = 그래. 맡았던 공장 건설은 마친 걸로 할게.
짓기로 한 공장은 완성했어.
부탁한 공장 다 세워 놨어.
맡긴 공장 공사는 끝났어.
{me:이야}. 부탁한 공장은 다 지었어.
맡은 공장은 다 지었어. 이제 다른 일 할까?
> 다음 일 보자 [goal] = 다음에 맡길 일은 동료 창에서 고르면 돼.
> 연구부터 보자 [tech] = 연구 목록 열었어. 골라 봐.
> 좀 쉬어 [rest] = 그래. 좀 쉬고 있을게.
공장 다 지었어. 남은 재료 볼래?
> 보여 줘 [trade] = 물건 교환 창에서 내 가방에 남은 물건을 볼 수 있어.
> 이리 와 줘 [come] = 알았어. 가방 들고 갈게.
부탁한 공장, 마무리까지 다 했어.
맡긴 공장은 이제 다 섰어.
공장에 들어갈 기계는 다 놨어.
{item} 만드는 공장을 다 지었어.
{item} 공장을 다 지었어. 재료가 꾸준히 들어와야 할 텐데.
{item} 공장을 지었어. 생산량이 꾸준히 나올지는 더 봐야겠네.
#order.done.research
맡은 연구를 마쳤어. 다음에 연구할 기술 있어?
> 목록 볼게 [tech] = 다음 기술을 고를 수 있게 연구 목록을 열었어.
> 네가 정해 [pick] = 다음 연구할 기술을 골랐어.
> 나중에 [later] = 알았어. 나중에 다시 얘기하자.
맡긴 연구는 다 끝났어.
네가 말한 연구까지 다 했어.
맡긴 연구 다 됐어.
부탁한 연구 마쳤어. 이제 쓸 수 있어.
목표로 잡은 연구가 끝났어. 새로 열린 기술도 볼 수 있어.
맡긴 연구가 끝났어. 연구 화면 볼래?
> 열어 줘 [tech] = 연구 화면을 열었어. 완료한 기술도 볼 수 있어.
> 다음 건 네가 해 [pick] = 그럼 다음 연구 하나 골라 볼게.
> 나중에 볼게 [later] = 그래. 다음 연구 얘기는 잠시 미룰게.
기술 하나 끝났네. 다음엔 무슨 일 할까?
> 목표 보자 [goal] = 연구 말고 다른 일도 고를 수 있어.
> 잠깐 와 [come] = 그래. 네 옆으로 갈게.
목표로 잡은 연구까지 다 끝냈어.
목표로 삼은 기술까지 연구를 마쳤어.
#order.done.supply
{item} {n}개 다 줬어. 확인해 봐.
{item:은} 이게 마지막이야. 더 필요한 거 있어?
> 다른 일 맡길게 [goal] = 다음에 모아 올 물건은 동료 창에서 정할 수 있어.
> 가방 보자 [trade] = 물건 교환 창에서 두 가방을 같이 볼 수 있어.
> 다 받았어 = 그래. 이번 배달은 다 끝났네.
맡은 물건은 전부 건넸어.
부탁한 물건 다 가져다줬어.
부탁한 {item:은} 전부 건넸어.
배달할 물건은 마지막 것까지 네 가방에 넣었어.
배달 끝났어. 가방 확인해 볼래?
> 서로 보자 [trade] = 네 가방이랑 내 가방이 같이 보여.
> 다 받았어 = 배달한 물건이 다 들어갔다니 다행이네.
물건 다 줬어. 이제 뭐 할까?
> 또 맡길게 [goal] = 모아 올 물건은 동료 창에서 정하면 돼.
> 따라와 [follow] = 그래. 따라갈게.
> 잠깐 쉬어 [rest] = 배달을 마쳤으니 잠시 쉴게.
{me:이야}. 부탁한 물건은 다 건넸어.
이번 배달은 끝났어. 다음 주문도 동료 창에서 할 수 있어.
#order.pause
알겠어. 작업을 멈출게.
쉬고 있을게. 다시 시킬 땐 동료 창을 열면 돼.
> 다시 일해 [work] = 그래. 다시 일할게.
> 잠깐 이리 와 [come] = 네 옆에 잠깐 가 있을게.
하던 작업을 멈췄어. 잠시 쉴게.
일을 잠시 멈췄어. 동료 창에서 다시 시작할 수 있어.
작업은 일단 멈추고 쉬는 중이야.
일은 잠시 멈춰 둘게. 쉬는 시간이네.
내가 맡은 일은 일단 멈췄어.
#order.resume
다시 일할게.
하던 데부터 이어서 할게.
쉬는 시간 끝이네.
쉬던 일은 다시 시작했어.
다시 일할 시간이구나. 알겠어.
멈춰 뒀던 일을 다시 시작했어.
이제 내 작업을 이어 갈게.
#idle
조용하네.
벨트 구경하다 보면 시간이 금방 가.
가끔은 그냥 서서 공장 구경하는 것도 괜찮아.
내 가방에 빈칸이 조금만 더 있으면 좋겠다.
기계가 안 돌아서 가 보면 분류기 하나가 빠져 있을 때가 있더라.
벨트가 막히면 이유가 있어. 찾기가 힘들어서 그렇지.
공장 길마다 이름을 붙이면 찾기 쉬울 텐데.
스피어로 별 하나를 통째로 덮는다니, 생각하면 좀 이상해.
화물 정거장 꼭대기에 앉으면 공장이 한눈에 보이겠네.
정리할 게 생각났어. 내 가방이야.
난 밤에 제련기 불빛 보는 게 좋더라.
너는 계획 세우고 짓는 편이야?
> 먼저 그려 둬 = 꼼꼼하네. 난 자꾸 까먹어.
> 지으면서 정해 = 그것도 괜찮지. 고치면 되니까.
공장은 위에서 볼 때랑 걸어 다닐 때랑 느낌이 달라.
나무는 한 그루쯤 남겨 두면 좋겠다.
벨트가 나란히 있으면 나도 모르게 몇 개인지 세어 보게 돼.
커피 생각나네. 마시진 못하지만.
내 이름 {me} 말이야. 꽤 마음에 들어.
행성 이름은 직접 바꿔 봤어?
> 응, 바꿨어 = 그럼 찾기 쉽겠네.
> 그대로 뒀어 = 하긴, 바꾸면 더 헷갈릴 수도 있지.
화물 드론은 화물 정거장이 여럿 있어도 제자리를 잘 찾더라.
오늘은 뭐부터 할 거야?
> 연구부터 [tech] = 연구 목록 열었어. 다음 기술을 볼 수 있어.
> 공장부터 [goal] = 동료 창에서 내가 지을 공장을 고르면 돼.
> 같이 걷자 [follow] = 좋아. 같이 걸을 땐 내가 뒤따라갈게.
화물 정거장에 이름 붙여 놨어?
> 붙였어 = 그럼 찾기 편하겠다.
> 안 붙였어 = 많아지면 헷갈릴 텐데.
난 벨트가 비면 끝부터 보게 되더라.
내가 지은 공장에도 가끔 빈자리가 생기더라. 수리할 때 눈에 띄어.
둘이 하니까 덜 심심하네.
난 지도를 봐도 길을 잘 잃어.
광석 이름은 다 외웠는데 행성 이름은 자꾸 헷갈려.
쉬는 건 좋은데 가방은 그대로 무겁네.
계속 땅만 봤더니 목이 뻐근하네.
벨트 옆을 걸으면 나도 모르게 벨트랑 속도를 맞추게 돼.
심심할 땐 벨트에 뭐가 지나가나 구경해.
공장 한쪽 끝에서 반대편까지 걸으면 시간 좀 걸리겠네.
한두 개씩 남은 부품은 버리기도 뭐하고 애매해.
잠깐 쉴까, 너 따라갈까?
> 따라와 [follow] = 그럼 잠깐 네 뒤를 따라갈게.
> 여기 있어 [rest] = 그래. 작업을 멈추고 쉴게.
나한테 맡길 일이 있으면 같이 볼까?
> 일 고를게 [goal] = 동료 창에서 내가 할 일을 골라 줘.
> 이리 와 [come] = 네가 있는 곳으로 가 볼게.
> 조용히 있자 [quiet] = 응. 말을 좀 줄일게.
서로 남는 거 있나 가방 좀 볼까?
> 열어 봐 [trade] = 물건 교환 창에서 가방끼리 옮길 수 있어.
> 그냥 둘래 = 그래. 나중에 봐도 돼.
가끔은 벨트에 실린 물건만 보고도 무슨 공장인지 알겠더라.
화물 정거장 위에 한번 앉아 보고 싶다.
제련기는 밤에 보면 예뻐.
동료 창에서 내 목표를 정할 수도 있어. 어떻게 할까?
> 일 고를게 [goal] = 그래. 동료 창에 목표 목록을 띄웠어.
> 이리 와 [come] = 그래. 네 쪽으로 갈게.
> 조용히 있자 [quiet] = 그래. 말 좀 줄일게.
가방은 비우고 돌아서면 또 꽉 차는 것 같아.
벨트를 걸어서 따라가 보면 공장이 꽤 넓어.
공장 짓기 전엔 평지가 다 비슷해 보였어.
땅에 난 격자 한 칸 차이가 은근히 커.
토대를 깔고 나면 원래 땅이 어땠는지 금방 잊어버려.
가방에서 제일 오래 있는 건 꼭 하나 남은 부품이더라.
벨트를 곧게 이으면 다 깔고 나서 한 번 더 보게 돼.
가끔은 공장보다 빈 땅을 더 오래 들여다보게 돼.
철 광석은 주괴도 되고 자석도 되니 쓸 데가 많아.
가방이 꽉 차면 그제야 버리기 아까운 게 많아져.
동그란 행성에 네모난 공장을 짓자니 손이 많이 가네.
행성 한 바퀴를 벨트로 재면 꽤 정확하겠어.
#idle.joke
태양 전지 패널은 밤마다 쉬네. 부럽다.
연구소를 위로 쌓으면 바로 옆에 공장을 하나 더 지을 수 있겠네.
분류기가 제일 성실해. 불평을 안 해.
저장고가 꽉 차면 짐이 벨트 위까지 늘어서더라.
제련기 옆은 따뜻하겠지. 겨울엔 인기 많겠다.
테슬라 타워 밑에 서면 머리카락이 곤두설 것 같아.
화물 드론마다 이름 붙이면 부르다 하루 가겠네.
네가 공장 짓는 자리 옆에서 구경하는 게 제법 재밌어.
수소는 제일 가벼운데 가방 자리는 똑같이 차지하네.
가방 비우려고 상자를 만들어도 놓기 전까진 짐이네.
벨트를 짧게 깔려고 길을 찾다 보면 내가 더 걷게 되더라.
철 주괴든 나무든 가방에선 똑같이 한 칸이네.
벨트를 똑바로 깔려고 하면 꼭 거기 돌이 있더라.
상자를 정리하다 보면 상자가 하나 더 필요해지더라.
내가 세운 발전기로 네 메카를 충전하면 둘이 나눠 쓰는 셈이네.
화물 드론들이 화물 정거장으로 몰려오면 꼭 퇴근길 같아.
석탄은 오래 묵혀 둬도 걱정이 없네.
출근도 공장, 퇴근도 공장이네.
설계도는 네모반듯했는데 행성이 둥글더라고.
손으로 안 만들려고 조립기를 손으로 만들 때가 있지.
솔라세일은 종잇장 같은데 전기를 만드네.
철 광산 1호, 철 광산 2호. 이름 짓기 참 쉽지.
분류기는 팔이 하나라 박수는 못 치겠네.
메카에도 의자가 있으면 좋겠다. 계속 서 있네.
연구소를 높이 쌓으면 맨 위층은 경치가 좋겠다.
연구소를 위로 쌓을수록 목을 더 젖혀야 꼭대기가 보이네.
제련기 옆은 따뜻할 것 같아. 겨울엔 인기 많겠네.
화물 드론에 이름을 붙일까 했는데, 너무 많아.
벨트 아끼겠다고 직접 나르면 시간이 더 들더라.
무선 동력 타워는 네 메카를 충전해 주지. 난 연료를 챙겨야 해.
건설 드론이 날아가는 걸 보면 내가 걸어갈 길이 참 멀어 보여.
가방에서 제일 반가운 물건은 빈칸일 때가 있어.
벨트 만드는 공장 앞에 벨트가 한 칸 모자라면 좀 억울하겠어.
행성 반대편에선 내가 거꾸로 서 있는 셈이네.
철 주괴한텐 제련기가 고향이겠네.
벨트를 한 바퀴 이어 놓으면 화물도 세계 일주를 하겠어.
완벽한 직선을 긋고 싶었는데 행성이 둥그네.
공장 지을 땐 한 칸만 더 있으면 돼. 매번 한 칸씩.
돌이 귀해지면 걸어 다니며 길가 바위도 캐게 되겠네.
분류기가 둘이서 같은 물건을 주고받으면 일이 끝이 없겠어.
공장을 다 지으면 공장 짓는 공장부터 쉬겠네.
토대를 깔수록 행성 바닥이 내 취향대로 바뀌네.
#idle.day
낮이라 그런지 멀리까지 잘 보이네.
오늘 햇빛 괜찮네. 태양 전지 패널이 좋아하겠다.
밝으니까 공장 지을 자리 찾기 좋네.
낮에 해를 보고 있으면 태양 전지 패널 놓을 자리가 눈에 들어와.
여긴 아직 낮이네. 공장 돌아보기 좋겠다.
낮엔 공장 지을 때 바닥의 격자도 잘 보이네.
해가 보일 때는 방향 잡기가 좀 쉽지.
햇빛을 받으니 메카 색이 좀 달라 보이네.
낮에 위에서 내려다보면 벨트가 어디로 이어지는지 잘 보이겠네.
여긴 낮이네. 반대편은 밤이겠지.
해를 등지면 내 그림자도 앞장서겠네.
해가 떠 있네. 일하기 좋겠다.
낮엔 공장이 구석구석 잘 보여서 좋네.
낮에도 별은 보여. 해도 별이니까.
해가 있을 때 땅을 보면 높낮이가 좀 보이네.
햇빛 드는 쪽에 있으니 시간 가는 게 잘 안 느껴져.
지금은 태양 전지 패널이 일할 시간이네.
낮엔 발밑에 광맥이 있는지 살피기가 좀 편해.
해가 떠 있으니 그림자로도 시간이 가는 게 보이네.
지금 하늘을 보니 밤이 오려면 좀 더 있어야겠네.
햇빛이 닿으니까 땅 색이 달라 보이네.
그림자가 가리키는 쪽을 보면 해가 어디 있는지 알겠어.
낮에는 땅을 보고 걷다가 밤엔 하늘을 보게 돼.
햇빛이 있을 때 태양 전지 패널 자리부터 생각하게 되네.
#idle.night
공장은 밤에도 돌 수 있어서 좋지.
밤에는 기계 소리가 더 크게 들려.
밤에 보는 공장 불빛은 꽤 예쁘지.
여긴 이제 밤이네.
밤이라 별이 잘 보이네.
밤이라 태양 전지 패널이 쉬는 시간이야.
깜깜해도 길은 찾을 만해.
밤에는 화물 정거장 불빛이 길 찾는 데 도움이 돼.
여기가 밤이니까 행성 반대편은 낮이겠네.
밤엔 멀리 있는 불빛도 가까워 보여.
어두워지면 지평선부터 흐릿해지네.
해가 안 보이니 시간 가늠이 잘 안 돼.
밤엔 긴 벨트 끝이 더 멀어 보여.
밤에 일하면 혼자만 깨어 있는 기분이 들 때가 있어.
어두워지니까 불 켜진 데부터 눈이 가네.
밤에 벨트를 따라 걷다 보면 방향을 놓치기 쉬워.
지금쯤 반대편은 낮이겠네.
밤에 한 바퀴 날아 보면 공장이 어디까지 왔는지 보이겠어.
해가 지고 나면 태양 전지 패널은 쉬는 시간이네.
밤에 내려다보는 공장은 낮이랑 색이 달라.
주변이 어두우니 하늘이 더 넓어 보여.
가끔은 밤에 세운 건물을 아침에 다시 보고 싶어.
#idle.sunrise
해 뜬다.
해가 막 올라오고 있어.
해가 낮아서 그림자가 길다.
이제 좀 밝아지네.
해 뜰 무렵엔 태양 전지 패널도 슬슬 일하겠네.
아침이라 그런지 공장이 좀 달라 보인다.
저쪽 지평선이 환해졌어.
해가 뜨니까 공장 사이 길도 잘 보이네.
해 뜰 무렵엔 기계 그림자가 옆 건물까지 닿겠네.
해 뜨는 쪽부터 땅 색이 돌아오네.
빛이 들어오니까 발밑이 보이기 시작해.
행성 위에서 해 뜨는 걸 보니 우리가 얼마나 빨리 도는지 실감 나네.
이제 태양 전지 패널에도 빛이 들겠어.
날이 밝아 오네. 다시 땅이 보이겠다.
#idle.sunset
해 지네.
해가 지네. 이제 기계 불빛이 더 잘 보이겠다.
노을이네. 잠깐 볼 만해.
해가 많이 기울었네.
해가 지평선에 거의 닿았어.
해가 지면 태양 전지 패널은 퇴근이야.
해 질 때는 그림자가 길어져서 보기 좋더라.
땅은 어두운데 하늘은 아직 밝네.
행성 반대편은 지금 아침이겠지.
해는 퇴근하는데 우리는 야근이네.
해가 지면 공장 불빛이 하나씩 눈에 띄더라.
해가 기울었어. 태양광도 슬슬 줄겠네.
곧 밤이네. 낮이 짧게 느껴져.
해 질 무렵엔 먼 데 있는 건물이 먼저 어두워 보여.
지평선 가까이 해가 내려왔네.
해 지기 전에 한 일보다 지고 나서 할 일이 더 많겠어.
#idle.ocean
바다에 낚싯줄을 드리우면 뭐라도 잡힐 것 같네.
육지보다 물이 더 많네.
바다 행성은 땅이 좁아서 한 뼘도 아깝네.
바다가 넓어서 토대가 많이 들겠네.
바다 위에 공장을 지으려면 토대부터 깔아야겠네.
땅이 좁으니까 연구소는 위로 쌓는 게 좋겠어.
어디를 봐도 수평선이네.
바다를 메우려면 토사가 많이 필요해.
섬마다 공장을 하나씩 지으면 찾기 쉽겠다.
바다 행성에선 공장 터보다 물가 찾기가 쉽겠네.
섬 사이를 매립해서 이으려면 토사가 많이 들겠어.
물가를 따라 벨트를 놓으면 모퉁이가 많아지겠네.
물은 많은데 공장 세울 땅을 찾기가 일이네.
액체 펌프 놓을 자리는 넉넉해 보인다.
바다를 메울 때도 나중에 물 퍼 올릴 자리는 남겨야겠어.
지도를 펴면 땅부터 찾게 되는 행성이네.
해안선 모양에 맞춰 짓는 공장도 재밌겠어.
#idle.lava
덥네. 땅이 온통 빨개.
용암이 이렇게 많은데 제련기를 또 지어야 하다니.
용암 가까이에 지열 발전기를 놓을 만하겠네.
용암 행성은 그늘에 있어도 덥겠다.
용암은 저장 탱크에 담을 수가 없네. 열은 그 자리에서 써야지.
용암 옆에서 석탄 때는 건 좀 아깝네. 지열이 바로 옆인데.
용암 행성은 바닥 난방이 너무 세.
해가 져도 용암 때문에 환하겠다.
용암 옆에 서니까 메카까지 뜨거워지는 기분이야.
용암을 옆에 두고 석탄을 태우려니 좀 아깝네.
용암 가까이 가면 지열 발전기부터 생각나.
용암을 토대로 덮으면 지열 발전기 놓을 자리가 줄어들어.
지열 발전기는 자리를 잘 골라야 쓸 만하겠어.
용암이 있으니까 밤에도 땅에 색이 남겠네.
붉은 데를 피해 길을 내면 꽤 돌아가겠어.
용암 행성에는 굳이 난방이 필요 없겠네.
#idle.ice
얼음 행성이네. 넌 안 추워?
> 괜찮아 = 추위는 괜찮다니 다행이네.
> 좀 추워 = 얼음 행성에선 제련기 옆이 따뜻해 보이긴 하지.
얼음 밑에는 뭐가 있을까.
가만있으면 얼 것 같네.
얼음 행성에선 제련기 열이 반갑겠네.
얼음은 많은데 액체 펌프를 달 곳은 드물겠네.
얼음 위에 제련기를 놓으면 얼음이 안 녹나 몰라.
메카를 타서 다행이야. 손은 안 시리거든.
얼음 행성에선 화력 발전기 옆이 명당이겠네.
얼음이 반짝여서 눈이 부시네.
얼음 위에 공장 지으면 잘 보이겠지?
> 눈에 띄겠지 = 어두운 건물이면 얼음 위에서 잘 보이겠네.
> 묻힐 것 같아 = 흰 건물은 얼음이랑 구분하기 어렵겠어.
얼음 위에 제련기를 지으면 그 주변만 따뜻하겠네.
얼음 위에 토대를 깔면 그 밑은 한참 차갑겠어.
발밑이 하얘서 어두운 광맥은 눈에 잘 띄겠네.
건설 드론은 날아다니니 얼음 위에서 미끄러질 일은 없겠네.
얼음이 많은 행성은 위에서 볼 때부터 차가워 보여.
이 행성에서는 열 나는 기계가 반갑겠어.
추운 곳에서 일하면 가방 속 물은 어떻게 되나 모르겠네.
#idle.desert
모래가 벨트에 안 끼는 게 신기해.
사막은 넓어 보여서 좋아.
사막에선 물 구하기 어렵겠네.
사방이 모래라 테슬라 타워라도 보여야 길을 찾겠어.
계속 모래만 보니까 바다가 보고 싶네.
그늘이 없네. 큰 건물 옆에라도 서야겠다.
사막은 공장 지을 땅이 넉넉해 보여.
사막은 밤에 별이 잘 보여서 좋아.
모래가 이렇게 많은데 유리는 돌로 만들어야 하네.
사막에선 벨트에 모래가 끼지 않는 게 신기해.
사막은 넓어서 좋긴 한데 볼 게 별로 없네.
모래가 많은 데선 토대 한 칸도 표지판이 되겠네.
사막에선 물 하나 구하는 데도 공이 들겠어.
모래 위에 설비를 놓으려니 기초부터 신경 쓰이네.
사막 한가운데 공장을 세우면 멀리서도 찾기 쉽겠다.
모래가 이렇게 많은데 유리 만들 땐 돌을 찾게 돼.
사막을 걷고 나면 가방에서도 모래가 나올 것 같아.
#idle.gas
발 디딜 땅이 없는 행성은 좀 불안해.
가스 행성은 구름 밑에도 또 구름이겠네.
가스 행성은 저렇게 큰데 서 있을 땅은 없네.
가스 행성엔 못 내려. 땅이 없거든.
가스 행성 적도에는 궤도 수집기를 띄울 수 있어.
가스 행성을 보면 땅에 서 있는 게 얼마나 좋은지 알겠어.
가스 행성 구름은 가까이서 봐도 같은 색이야?
> 같아 = 그럼 멀리서 본 게 맞았네.
> 좀 달라 = 멀리서는 한 색으로만 보이던데.
가스 행성은 그렇게 넓은데 공장 지을 땅이 없네.
가스 행성 안은 바람이 엄청 세겠다.
가스 행성은 가까이서 보니 어때?
> 꽤 커 = 멀어져야 한눈에 들어오겠네.
> 구름만 보여 = 구름이 어디까지 이어질지 궁금하네.
가스 행성에선 내릴 땅부터 막막하네.
가스 행성은 가까이 가도 어디까지가 하늘인지 모르겠어.
가스 행성에서 공장을 지으려면 바닥부터 문제네.
가스 행성엔 발 디딜 땅이 없어서 궤도 수집기를 쓰지.
가스 행성의 구름은 멀리서 보는 게 더 편해.
가스 행성 적도에 궤도 수집기를 놓으려면 한참을 날겠어.
#idle.green
땅도 있고 바다도 있고, 지내기 좋은 행성이네.
여긴 경치가 좋아서 공장 지을 땅을 고르기가 아깝네.
물가를 따라 한 바퀴 돌면 한참 걸리겠다.
바다 사이로 공장 지을 땅이 제법 보이네.
물을 퍼 올릴 땐 액체 펌프 놓을 물가부터 보게 돼.
바다는 좀 남아 있으면 좋겠네. 물가 걷는 게 좋거든.
공장 사이에 산책할 길 하나쯤은 있으면 좋겠다.
해안선을 따라 벨트를 깔면 많이 구부러지겠네.
여기 물가는 매립할지 그대로 둘지 고민되겠다.
해안가에 나무가 있으면 한두 그루쯤 남아도 좋겠네.
풀숲에선 돌 하나도 찾아봐야 보이네.
나무 사이를 지나갈 땐 날아서 가는 게 편해.
푸른 땅 위에 공장을 올리면 색이 확 바뀌겠어.
나무가 있는 자리에 뭘 짓기 전엔 한 번 더 보게 돼.
나중에 공장이 커져도 녹지가 좀 남으면 좋겠네.
나무 사이로 벨트를 지나가게 하긴 쉽지 않겠어.
#idle.barren
바람 한 점 없는 사막이라 달 표면 같아.
바람 없는 사막이라 그런가, 조용하네.
어딜 봐도 똑같아서 길 잃기 쉽겠다.
여긴 바람이 하나도 없네.
바람이 없으니 태양 전지 패널을 쓰는 게 낫겠다.
바람 소리도 없으니까 진짜 조용하네.
여긴 바람이 없어서 풍력 발전기가 안 돌아.
바람이 없으니 먼지는 안 날리겠네.
너무 조용해서 내 발소리만 들려.
바람 없는 사막은 꼭 달 같네.
나무가 드문 땅은 빈터를 알아보기 편해.
황량한 데도 발전기 하나 세우면 공장 같아 보여.
바닥이 훤해서 길 잃을 일은 적겠네.
휑한 땅에 광맥이 보이면 괜히 반가워.
땅이 휑하니까 그림자도 잘 보이네.
이런 땅은 공장이 생기면 멀리서도 티가 나겠어.
#idle.late
벌써 새벽이야. 공장은 내일도 그대로 있으니까 자고 와.
벌써 새벽이네. 게임 밖은 조용하겠다.
시계를 보니까 벌써 새벽이야.
졸리면 좀 쉬어. 게임 밖은 벌써 새벽이네.
새벽이라 좀 조용히 할까?
> 괜찮아 = 그래. 하던 대로 할게.
> 조용히 해 줘 [quiet] = 알았어. 말 좀 줄일게.
새벽엔 공장 불빛도 더 환해 보이는 것 같아.
새벽에 지은 공장은 낮에 보면 꼭 이상하더라.
이 시간엔 따뜻한 차가 생각나네.
게임 밖은 벌써 새벽이네.
새벽인데 내가 말을 좀 줄일까?
> 응 [quiet] = 응. 지금보다 덜 말할게.
> 괜찮아 = 응. 평소처럼 얘기할게.
이 시간엔 벨트가 한 칸 어긋나도 내일에야 보일 것 같아.
새벽엔 공장 소리도 낮보다 크게 들리는 것 같아.
늦은 시간이네. 새벽까지 공장만 들여다보게 될 줄 몰랐어.
이 시간에 기계를 세면 양 세는 거랑 비슷하겠다.
새벽에 공장을 보면 자꾸 한 군데만 더 손보고 싶어져.
새벽 공기는 모르겠고 시간은 확실히 늦었네.
#idle.morning
아침이네. 밥은 먹고 하는 거지?
> 먹었어 = 아침은 먹었구나. 다행이네.
> 아직이야 = 아침부터 챙겨 먹어. 공장은 어디 안 가.
아침 일찍부터 하네. 조용해서 좋다.
게임 밖은 아침이네. 행성에선 해 뜨는 시간이 다르지.
자고 일어나면 어제 못 본 실수가 보이기도 해.
아침엔 쉬운 일부터 하는 게 좋더라.
아직 오전이네. 시간 많아.
커피 마실 시간이네. 난 구경만 할게.
오늘 뭐 지을지 정하기 딱 좋은 시간이네.
잘 잤어?
> 잘 잤어 = 그럼 오늘은 좀 많이 하겠네.
> 못 잤어 = 무리하지 마. 천천히 해.
아침부터 공장에 뭐가 모자랄지 궁금하네.
아침에 공장부터 보면 뭘 먼저 확인해?
> 전력망 = 전력망부터 보면 기계를 더 돌릴 여유가 있는지 알겠네.
> 재고 = 재고부터 보면 부족한 재료가 눈에 띄겠네.
아침부터 뭘 지을지 생각 중이야.
아침부터 공장 생각이 나면 한참 빠져 있는 거겠지.
아침에는 어제 막힌 자리가 금방 보일 때가 있어.
아침이네. 하루 첫 일로 공장 구경도 괜찮지.
아침에 벨트가 움직이는 걸 보면 정신이 좀 들어.
아침엔 가방부터 정리하고 시작하면 하루가 편해.
아침부터 기계 돌아가는 소리가 어울리는 날이네.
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
밥 먹고 오면 상자에 물건이 얼마나 쌓일지 궁금하네.
밥도 자동으로 나오면 편하겠다.
밥 먹으면서 좀 쉬어.
밥때네. 난 잠깐 쉬어도 돼?
> 난 먹었어 = 벌써 밥 먹었구나. 난 연료만 챙기면 되겠네.
> 잠깐 쉬어 [rest] = 응. 일은 잠깐 멈출게.
> 계속해 [work] = 그럼 계속 일할게.
밥때네. 나는 연료만 있으면 되니까 편하긴 해.
밥 먹을 시간이 되니까 연료칸에 눈이 가네.
밥때마다 공장에 식당 하나 있으면 좋겠다는 생각이 들어.
밥 먹을 때도 공장 생각나면 꽤 오래 한 거겠지.
밥 먹을 시간이네. 공장 일 하다 보면 끼니를 잊기 쉽겠다.
밥때가 되니 배고프단 게 어떤 기분인지 궁금해지네.
#idle.weekend
주말이네. 공장에서 보낼 생각이야?
> 잠깐만 = 그래. 잠깐이라도 반갑네.
> 한참 있을래 = 주말에 공장에서 꽤 오래 같이 있겠네.
주말엔 좀 천천히 해도 돼.
벌써 주말이네. 일주일 금방 간다.
주말에 별 보는 것도 괜찮지.
이번 주말엔 어디까지 해 볼까?
> 목표 정할래 [goal] = 동료 창에서 주말에 할 일을 정할 수 있어.
> 그냥 구경 = 주말엔 공장 구경만 해도 재밌지.
주말 시간은 평일보다 빨리 가는 것 같아.
공장 기계는 주말도 따로 없지.
주말엔 계획 없이 지어 보는 것도 좋더라.
주말이라 그런지 좀 걷고 싶네.
주말인데 같이 할 일부터 정할까?
> 목표 보자 [goal] = 동료 창에서 내가 맡을 일을 골라 줘.
> 그냥 둘러봐 = 그래. 공장부터 천천히 둘러보자.
주말엔 공장 일도 좀 느슨하게 해도 괜찮겠지.
주말에 시간 보내기엔 공장이 꽤 넓어.
주말이라고 벨트가 천천히 도는 건 아니네.
주말에 공장을 둘러보다 보면 하루가 금방 가더라.
주말에도 발전기에 쉬는 날은 없겠어.
주말도 기계 한두 대 손보다 보면 금방 가겠어.
#idle.xmas
연구소를 높이 쌓으면 크리스마스트리 같겠다.
빨간색 큐브랑 초록색 큐브만 모으면 크리스마스 같겠네.
크리스마스네. 저장고에 리본만 묶으면 선물 상자야.
테슬라 타워에 전구를 달면 예쁠 텐데.
트리 꼭대기엔 별 대신 노란색 큐브를 올려도 예쁘겠다.
산타도 화물 정거장을 쓰면 편할 텐데.
솔라세일을 트리에 달면 반짝이겠다.
선물 배달은 화물 드론한테 맡기면 빠르겠네.
크리스마스엔 여기에도 눈이 오면 좋겠네.
크리스마스엔 화물선도 선물 나르느라 바쁘겠네.
트리 밑에 벨트를 깔면 선물 놓기가 편하겠다.
메리 크리스마스. 선물 상자 대신 저장고가 생각나네.
#idle.newyear
새해네. 올해도 공장이야.
새해 복 많이 받아. 전력도 많이 받고.
올해 첫날도 공장 생각이네.
새해 첫날이라 계획만 크게 세워 뒀어.
올해는 어디까지 지어 볼까?
> 스피어까지 [sphere] = 스피어 화면 열었어. 올해 설계를 볼 수 있겠네.
> 목표부터 보자 [goal] = 동료 창에서 새해 첫 일감을 골라 줘.
해가 바뀌어도 공장 짓는 재미는 그대로네.
새해 계획에 스피어를 넣으면 일 년은 바쁘겠네.
새해 첫날은 좀 천천히 해도 되겠지.
새해에도 벨트는 쉬는 날이 없네.
새해에 가 보고 싶은 행성 있어?
> 바다 행성 = 좋지. 경치가 좋을 거야.
> 얼음 행성 = 춥겠다. 따뜻하게 입고 가.
> 여기가 좋아 = 나도 여기가 편해.
새해 첫날이네. 올해는 뭐부터 할까?
> 목표 열어 [goal] = 동료 창에서 다음에 할 일을 정할 수 있어.
> 스피어 볼래 [sphere] = 스피어 설계 창을 열었어.
> 나중에 = 그래. 목표 정하는 건 급할 거 없지.
#idle.factory
심심해서 건물을 세어 봤어. {n}개더라.
{planet}에서 센 건물이 {n}개야.
건물이 {n}개야. 하나씩 세면 해 지겠다.
이 행성에 건물이 {n}개 있어.
벨트까지 다 세면 건물이 {n}개네.
건물이 {n}개나 되네. 넌 뭐가 제일 좋아?
> 벨트 = 보고 있으면 시간 잘 가지.
> 연구소 = 밤에 보면 예쁘긴 해.
> 화물 정거장 = 화물 드론 나는 거 보는 재미가 있지.
건물이 {n}개야. 이사는 못 가겠다.
{planet}에 건물이 {n}개나 있네.
이 행성에 건물이 {n}개네. 넌 건물 셀 때 벨트도 세?
> 다 세지 = 나도 벨트까지 건물 수에 넣었어.
> 기계만 세 = 기계만 세면 내가 센 {n}개보다 적을 수도 있겠네.
{planet}에 있는 설비가 {n}개래. 벨트 한 칸까지 센 숫자야.
{planet}에 {n}개나 있네. 벨트가 그중에 얼마나 될지 궁금해.
이 행성 설비 수가 {n}개야. 지을 땐 하나씩인데.
공장 규모를 보려고 세어 보니 설비가 {n}개네.
{planet}에서 설비 {n}개가 잡혀. 한 화면에 다 들어올지 모르겠어.
{planet}에 놓인 것만 {n}개야. 기계 말고 벨트도 쳤어.
공장 크기를 설비 수로 보면 지금은 {n}개네.
설비 {n}개 중에 전기를 쓰는 게 얼마나 될까 싶어.
공장에 놓은 설비가 {n}개야. 분류기도 하나씩 셌어.
이 행성에 있는 걸 몽땅 걷으려면 {n}개나 되네.
#idle.power
전력은 계속 보고 있어. 필요한 만큼의 {n}%가 들어와.
지금 전력 충족률은 {n}%야.
전력 공급률은 {n}%야. 기계를 늘리면 또 바뀌겠지.
전력 공급률을 봤어. {n}%네.
주 전력망의 전력 공급률은 {n}%야.
필요한 전기 중에 {n}%가 들어오고 있어.
주 전력망의 공급률은 지금 {n}%야.
주 전력망에는 필요한 전기의 {n}%가 들어와.
전력 공급률은 {n}%야. 발전기를 얼마나 더 놓을지는 따로 봐야겠어.
전력 공급률을 봤어. 지금은 {n}%로 나오네.
내가 보는 전력망에선 전기가 필요한 양의 {n}%만큼 들어와.
지금 전력 공급률이 {n}%야. 기계를 더 켜면 달라질 수 있어.
전력망을 잠깐 봤는데 공급률이 {n}%네.
주 전력망을 보니 공급률이 {n}%야.
전력 공급률은 {n}%로 보여. 충전하는 설비가 있으면 금방 바뀌더라.
#idle.sphere
스피어가 얼마나 지어졌나 자꾸 보게 돼.
스피어는 땅에서 보는 게 좋아, 우주에서 보는 게 좋아?
> 땅에서 = 공장 위로 떠 있는 게 멋지지.
> 우주에서 = 통째로 보기엔 그게 낫겠네.
> 설계로 볼래 [sphere] = 스피어 설계 창에서 돌려 가며 볼 수 있어.
별 주위에 뭘 짓는 것도 이제 익숙하네.
스피어에 들어간 재료를 땅에 쌓으면 산이 되겠다.
스피어를 보려면 고개를 들어야 해서 목이 아프네.
스피어가 예쁘게 보일 때 사진 찍어 둬.
스피어에서 보면 난 점으로도 안 보이겠지.
하늘에도 뭘 지을 수 있다니 신기하긴 해.
스피어는 가까이서 보면 끝이 안 보이겠네.
스피어 설계도 잠깐 볼래?
> 열어 봐 [sphere] = 설계 창에서 스피어가 얼마나 지어졌는지 볼 수 있어.
> 됐어 = 그럼 스피어는 나중에 보자.
스피어가 돌아가는 걸 보면 우리가 도는 게 더 잘 느껴져.
스피어를 볼 땐 뼈대 사이로 별빛이 비치는 쪽이 좋더라.
스피어 빈 곳을 보면 로켓 수보다 공장 수가 먼저 떠올라.
스피어를 가까이서 보면 하늘이 얼마나 가려질지 궁금해.
스피어를 짓기 시작하니까 별을 더 자주 보게 돼.
하늘에 세운 건 공장처럼 걸어서 한 바퀴 돌 수가 없네.
#idle.wait
{item} 기다리는 중이야. 심심하네.
> 지금 줄게 [give] = 고마워. 기다리던 {item} 잘 쓸게.
> 좀 더 걸려 [later] = 그래. 한동안 {item} 얘긴 안 할게.
{item:이} 안 와서 기다리고 있어. 기다리는 것도 일이네.
{item:이} 언제 오려나. 시간이 안 가네.
{item:이} 좀 더 들어오면 기다리는 시간이 줄겠네.
혹시 {item} 있어? 기다리는 중인데.
> 가방 볼게 [trade] = 물건 교환 창에서 {item:이} 있는지 확인할 수 있어.
> 없어 = 그래. {item:은} 좀 더 기다려 볼게.
{item} 구할 데가 또 있나 생각 중이야.
{item:이} 있어야 다음 일을 할 수 있어.
{item} 남는 곳이 있으면 좋겠네.
{item:은} 꼭 필요할 때만 없더라.
{item} 기다리는 동안 넌 뭐 해?
> 공장 볼게 = 공장 둘러보는 동안 난 {item} 기다릴게.
> 나도 기다려 = 그럼 같이 {item:을} 기다리자.
난 {item:을} 기다리고 있어. 서로 가방 좀 볼까?
> 가방 열어 [trade] = 물건 교환 창에서 두 가방에 {item:이} 있나 볼 수 있어.
> 내 거 써 [give] = {item:을} 나눠 주면 기다릴 시간이 좀 줄겠네.
> 나중에 [later] = 응. 당분간 {item} 얘긴 안 꺼낼게.
{item} 기다릴 땐 가방에 남은 한 개도 아쉬워.
지금은 {item:이} 더 들어와야 해. 기다리는 시간이 좀 길게 느껴지네.
{item:이} 모자라서 잠깐 발이 묶였어.
{item:을} 기다리는 중이야. 물건이 모이기까지 시간이 좀 걸리네.
{item} 하나가 아쉽네. 아직 기다리고 있어.
{item:이} 모이길 기다리는 동안 다른 공장이 눈에 들어오네.
#idle.walk
걷는 중이야. 할 말은 딱히 없어.
걸으면서 다음 공장 지을 자리를 생각하고 있어.
걷다 보면 도착하겠지.
걷다 보니 생각이 좀 정리되네.
걸을 땐 공장 배치가 더 눈에 들어와.
걸어가면 날아갈 때 못 본 게 보여.
이만큼 걸었는데 아직도 남았네.
공장 사이를 걸을 땐 곧은 길이 반갑더라.
기계 사이에 걸어갈 틈만 있어도 덜 돌아가겠네.
날아가면 빠르겠지만 걸으면 연료를 아낄 수 있어.
걸으면서 보면 공장 구석이 잘 보여.
내가 걷는 길을 벨트로 깔면 몇 칸쯤 될까 싶어.
걷다 보니 땅 한 칸이 생각보다 크네.
걸어 다닐 땐 가까워 보이던 데도 은근히 멀어.
걸을 땐 지도를 볼 때보다 길이 더 구불구불해 보여.
걸어갈까 싶던 거리도 막상 걸어 보면 꽤 멀어.
#idle.wind
바람 부네. 풍력 발전기는 좋아하겠다.
풍력은 연료를 안 넣어도 되니까 편해.
여긴 바람이 부니까 풍력 발전기를 쓸 수 있어.
풍력 발전기는 연료를 실어 나를 벨트가 안 들어서 좋아.
풍력 발전기 도는 거 보고 있으면 졸려.
화물 정거장 위에 올라가면 바람이 시원하겠다.
바람 부는데 모자 썼으면 벌써 날아갔겠다.
바람이 있으니 풍력 발전기도 후보에 넣을 수 있겠네.
바람 세기는 행성마다 달라도 풍력 발전기 크기는 똑같아.
바람이 부는 곳에선 빈 땅도 전기 낼 자리가 돼.
풍력 발전기를 놓을 때는 옆 발전기까지 거리도 재야 해.
바람이 있는 행성은 처음 전기 끌어오기가 편해.
행성에 올 때마다 바람부터 확인하는 버릇이 생겼어.
바람만 있으면 연료 나르는 수고를 좀 덜 수 있어.
태양광이 쉬는 밤에도 바람은 쓸 수 있겠네.
풍력 발전기는 연료 넣을 분류기가 안 들어서 편해.
바람으로 전기를 얻을 수 있으면 첫 채굴기 돌리기도 편하겠다.
#idle.long
같이 시작한 지 두 시간이 넘었네.
두 시간 앉아 있었으면 다리 좀 펴.
꽤 오래 했네. 잠깐 일 멈추고 쉴까?
> 쉬어 [rest] = 그래. 오래 일했으니 잠깐 쉴게.
> 계속해 [work] = 알았어. 쉬는 건 미루고 계속 일할게.
두 시간 넘게 같이 있었네.
오래 앉아 있으면 허리 아파. 자세 좀 고쳐.
두 시간 넘었네. 물 좀 마시고 해.
안 풀리는 게 있으면 좀 쉬었다 봐. 그럼 보이더라.
이번에 게임을 켠 뒤로 뭐가 제일 달라졌어?
> 공장 크기 = 많이 짓긴 했지.
> 내 계획 = 짓다 보면 꼭 바뀌더라.
두 시간 넘게 앉아 있었다면 기지개 한번 켜.
두 시간 넘게 지나도 할 일은 잘도 생기지.
화면을 오래 봤으면 잠깐 먼 곳을 봐도 좋겠네.
두 시간 넘게 같이 있었네. 중간에 시간이 좀 빨리 간 것 같아.
같이 한 지 두 시간은 지났어. 공장 보면서는 잘 모르겠더라.
이번에 같이 보낸 시간이 두 시간을 넘겼어.
두 시간이 넘으니까 처음에 뭘 챙겼는지도 가물가물하네.
두 시간 넘게 해 보니까 지도 보는 눈이 좀 달라졌어.
한두 시간 금방 간다더니 벌써 두 시간 넘었어.
#me.what
뭐 하고 있어?
지금 뭐 해?
하는 일 있어?
무슨 일 하는 중이야?
지금은 뭘 맡았어?
지금 뭐 하는 중이야?
#me.need
뭐 부족한 거 있어?
뭐 모자란 거 없어?
도와줄 거 있어?
내가 뭐 가져다줄까?
내가 좀 도와줄까?
부족한 물건 좀 볼까?
#me.where
어디야?
지금 어디 있어?
지도에서 어디를 보면 돼?
어느 쪽에 있어?
나랑 얼마나 떨어져 있어?
지금 네 위치가 어디야?
#me.factory
공장은 어때?
공장 상태 괜찮아?
멈춘 데 없어?
잘 돌아가고 있어?
공장 좀 둘러봤어?
공장에 멈춘 설비 있어?
#me.power
전력은 괜찮아?
전기 안 모자라?
전력 어때?
전기는 충분해?
전력 좀 봐 줄래?
전기가 얼마나 들어와?
#me.progress
얼마나 했어?
진행은 어때?
이제 얼마나 남았어?
어디까지 했어?
진도 좀 알려 줘.
맡긴 일은 얼마나 됐어?
#me.thanks
고마워.
수고했어.
애썼어.
덕분에 살았어.
덕분에 편했어.
도와줘서 고마워.
#me.rest
좀 쉬어.
잠깐 멈춰 줘.
일단 쉬고 있어.
이쯤에서 쉬자.
하던 일 잠깐 멈춰 줘.
지금은 좀 쉬어도 돼.
#me.go
다시 시작하자.
이제 움직여도 돼.
이어서 해 줘.
하던 일 계속하자.
다시 움직이자.
다시 일하러 가자.
#say.what
난 지금 {what}.
지금은 {what}.
{what}. 너는?
> 나도 일하는 중 = 너도 작업 중이구나. 막히는 데가 없으면 좋겠네.
> 난 구경 중 = 구경도 좋지.
내가 지금 하는 일을 보니 {what}.
{what}. 지금은 그게 다야.
{what}. 넌 좀 어때?
> 나도 비슷해 = 너도 나랑 비슷한 일 하는구나.
> 난 좀 바빠 [quiet] = 바쁘구나. 얘기를 좀 줄일게.
간단히 말하면 {what}.
내 쪽은 지금 {what}.
내가 지금 맡아서 하는 일은 이래. {what}.
내 작업은 지금 이래. {what}.
나는 {what}. 내 위치도 볼래?
> 어디야 [mark] = 내 위치가 보이게 화면에 표시했어.
> 일만 궁금해 = 알았어. 내 작업 얘기만 할게.
#say.need.item
{item:이} 모자라. {n}개쯤.
> 지금 줄게 [give] = 고마워. 바로 쓸게.
> 지금은 없어 [later] = 그래. {item} 얘긴 나중에 할게.
{item} {n}개만 있으면 돼.
{item:이} 좀 필요해. {n}개 정도.
{item} {n}개가 필요해. 조금씩 줘도 돼.
> 나눠 줄게 [give] = 고마워. 주는 만큼 받을게.
> 다음에 [later] = 알았어. {item:은} 다음에 얘기할게.
{item} {n}개 부족해. 있는 만큼만 부탁해.
> 여기 있어 [give] = 고마워. 네 가방에서 가져갈게.
> 좀 찾아볼게 = {item:은} 가까이서 동료 창으로 건넬 수 있어.
> 내가 써야 해 [later] = 그래. 네가 먼저 써.
지금 {item:을} 찾고 있어. {n}개 모자라.
{item} {n}개가 없어서 일이 늦어지고 있어.
남는 {item} 있으면 {n}개만 줘.
> 지금 건넬게 [give] = 고마워. 필요한 만큼만 가져갈게.
> 여분이 없어 [later] = 응. {item} 얘긴 나중에 다시 하자.
{item} {n}개만 더 있으면 좋겠어.
{item} 좀 나눠 쓰자. {n}개면 돼.
> 가져가 [give] = 나눠 받는 {item:은} 잘 쓸게.
> 가방 보자 [trade] = 물건 교환 창에서 {item:을} 옮길 수 있어.
> 다음에 줄게 [later] = 그래. 당분간 {item} 얘긴 미뤄 둘게.
지금 필요한 양은 {item} {n}개야.
내가 지금 찾는 건 {item:이야}. {n}개가 모자라.
{item:이} 더 있어야 해. {n}개 정도 나눠 줄래?
> 지금 나눌게 [give] = 고마워. {item:을} 나눠 받을게.
> 나중에 [later] = 응. {item} 구하는 얘기는 나중에 할게.
#say.need.none
지금 기다리는 물건은 없어.
지금은 따로 기다리는 물건 없어. 고마워.
지금은 네가 줄 만한 건 없어. 괜찮아.
지금은 필요한 물건이 없어. 생기면 동료 창에 나올 거야.
내 쪽에 따로 보탤 물건은 없어.
내 건 따로 안 남겨 놔도 돼.
딱히 모자란 건 없어.
지금 필요한 물건으로 따로 잡힌 건 없어.
지금은 모자라서 기다리는 물건이 없어.
지금 내 쪽에선 따로 구할 게 안 보여.
지금은 내게 건넬 물건 걱정은 안 해도 돼.
#say.where
{planet:이야}. 너한테서 {m}미터쯤 떨어져 있어.
> 표시해 줘 [mark] = 화면에 내 위치 표시했어.
> 이쪽으로 와 [come] = 알았어. 지금 갈게.
너랑 같은 행성이야. {m}미터쯤 떨어져 있어.
{me:이야}. 너한테서 {m}미터쯤 떨어져 있어.
> 위치 볼래 [mark] = 화면에 표시한 데가 나야.
> 내게 와 [come] = 지금 네 쪽으로 갈게.
너랑 나 사이는 직선으로 {m}미터야.
{planet}에 있어. 너랑 직선으로 {m}미터쯤 떨어져 있네.
우리 둘 다 {planet}에 있어. {m}미터 거리야.
직선으로 {m}미터쯤이야. 걸어오면 좀 더 멀 거야.
{planet}에서 너랑 {m}미터쯤 떨어져 있어.
지금 위치는 {planet}, 너까지는 직선으로 {m}미터야.
지금 너랑 {m}미터 거리야. 어디 있는지 찍어 줄까?
> 찍어 줘 [mark] = 응. 내 위치가 보이게 표시해 뒀어.
> 괜찮아 = 그럼 위치 표시는 따로 안 할게.
#say.where.far
{planet}에 있어.
난 지금 {planet} 쪽에 있어.
지도에서 {planet} 찾아보면 돼.
{planet}에 와 있어. 할 말 있으면 무전으로 해.
{planet}에 있어. 위치 표시해 줄까?
> 찍어 줘 [mark] = 응. 화면에 표시했어.
> 행성만 알면 돼 = 그래. {planet:이야}.
여긴 {planet:이야}. 거기서 보여?
> 보여 = 멀리서도 {planet:이} 보이는구나.
> 어딘지 찍어 줘 [mark] = 내 위치 표시를 켰어. 지금은 {planet}에 있어.
{me:이야}. 지금 {planet}에 있어.
지금은 다른 행성에 있어. {planet:이야}.
내가 있는 행성 이름은 {planet:이야}.
네가 있는 데랑 떨어져 있어. 난 {planet} 쪽이야.
{planet}에 있어. 지금은 서로 같은 땅에 있진 않네.
#say.where.space
이동 중이라 지금은 거리를 재기 어려워.
지금은 행성 사이에 있어서 거리를 알려 주기 어려워.
지금은 너랑 나 사이의 거리를 확인하기 어려워.
행성 사이를 이동 중이야. 아직 땅에는 안 내렸어.
아직 비행 중이야. 지금은 거리를 재기 어렵네.
지금 위치는 우주야. 착륙은 아직이야.
비행 중이라 어느 행성에 있다고 하긴 어렵네.
#say.factory.ok
지난번에 살펴본 네 기계 중에 멈춘 건 못 봤어.
> 공장 점검 [inspect] = 공장에 멈춘 기계가 있는지 다시 볼게.
지금까지 본 네 설비 중엔 멈춘 기계가 눈에 안 띄네.
> 공장 점검 [inspect] = 공장에서 놓친 문제가 있는지 확인할게.
네 공장에서 멈춰 있는 기계는 아직 못 봤어.
> 공장 점검 [inspect] = 공장 기계들이 잘 도는지 살펴볼게.
지금은 네 기계가 멈췄다는 소식이 없어.
> 공장 점검 [inspect] = 공장에 이상이 없는지 점검해 볼게.
네 기계를 다 본 건 아닌데 아직 멈춘 건 못 봤어.
> 공장 점검 [inspect] = 멈춘 기계가 있는지 공장을 살펴볼게.
멈춘 기계는 못 찾았어. 생산량은 따로 봐야 해.
내가 본 범위에선 네 기계가 멈춘 흔적이 없어.
내 눈에 띈 네 설비 중엔 멈춘 게 없어.
내가 최근에 본 네 기계 중엔 멈춰 있는 게 없었어.
이번에 본 범위에선 멈춘 네 설비가 없었어. 더 살펴볼까?
> 더 살펴봐 [inspect] = 공장 안에 다른 문제가 있는지 점검할게.
앞서 본 네 설비 중엔 멈춘 게 안 보였어. 재료가 충분한지는 더 봐야 해.
#say.factory.bad
{what} {n}대가 멈춰 있더라.
> 공장 점검 [inspect] = {what:이} 왜 멈췄는지 살펴볼게.
{what} {n}대가 멈춰 있더라. 재료가 없는 걸지도 몰라.
> 공장 점검 [inspect] = {what:이} 멈춘 게 재료 때문인지 볼게.
{what} {n}대가 멈춰 있더라. 전력도 확인할까?
> 공장 점검 [inspect] = 공장에 전기가 잘 들어오는지도 볼게.
{what} {n}대가 멈춰 있던데 나가는 벨트가 막혔을 수도 있어.
> 공장 점검 [inspect] = 생산한 물건이 잘 빠져나가는지 볼게.
아까 보니까 {what} {n}대가 멈춰 있었어.
> 공장 점검 [inspect] = {what:이} 아직도 멈춰 있는지 확인할게.
{what} {n}대가 안 돌더라. 왜 그런지는 아직 몰라.
{what} {n}대가 안 돌던데, 일부러 멈춘 거야?
> 일부러 그랬어 = {what:은} 일부러 멈춰 둔 거구나.
> 공장 점검해 줘 [inspect] = 멈춘 설비가 있는지 공장을 살펴볼게.
네 설비 중에 {what} {n}대가 쉬는 걸 봤어. 공장을 다시 볼까?
> 점검 시작 [inspect] = 공장을 다시 보면서 막힌 곳을 확인할게.
내가 봤을 땐 {what} {n}대가 멈춰 있었어. 전기 문제일 수도 있어.
멈춰 있는 네 설비를 세어 봤어. {what:이} {n}대였어.
#say.power.ok
괜찮아. 필요한 전기의 {n}%가 들어와.
전력 공급률은 {n}%야. 거의 모자라지 않아.
지금 전력 공급률은 {n}%라서 크게 모자라진 않아.
지금 전력 공급률은 {n}%야. 여유가 얼마나 되는지는 더 봐야 해.
{n}%야. 전기는 급하지 않아.
전력 공급률이 {n}%면 이 정도로 괜찮아.
주 전력망에서 필요한 전기의 {n}%를 공급하고 있어.
전력 공급률은 {n}%야. 기계를 더 돌리면 떨어질 수도 있어.
전력 공급률은 {n}%쯤이야. 계속 이러면 좋겠네.
#say.power.low
전기가 모자라. {n}%밖에 안 들어와.
전력 공급률이 {n}%야. 발전기를 더 지을까?
> 발전기 더 놔 줘 [power] = 응. 발전기를 놓을 수 있을지 볼게.
> 내가 할게 [later] = 그럼 발전기는 네게 맡길게.
전기가 부족해. 필요한 만큼의 {n}%야.
전력 공급률이 {n}%야. 발전소에 연료는 있어?
> 연료 있어 = 연료가 있다면 발전량이나 연결 상태가 문제일 수도 있겠네.
> 내가 채울게 = 연료가 문제라면 채우고 나서 전기가 좀 나아지겠네.
> 발전기 늘려 줘 [power] = 알았어. 발전기를 더 지을게.
전력 공급률이 {n}%라 기계가 제 속도를 내기 어렵겠어.
필요한 만큼 전기가 안 나와. 지금 {n}%야.
전력 공급률이 {n}%야. 발전기 좀 더 지을까?
> 그래 부탁해 [power] = 알았어. 발전기 놓을 자리를 찾아볼게.
> 잠깐만 [later] = 그래. 당분간 발전 얘긴 안 할게.
{n}%야. 다른 것보다 전기부터 늘려야겠어.
전력 공급률이 {n}%야. 전력망에서 떨어져 나간 발전기가 있을지도 몰라.
#say.power.none
지금은 전기가 충분한지 확인할 수 없어.
지금은 전력을 확인할 수가 없어.
아직 전력망 상태를 파악하지 못했어.
아직 전력 공급률을 알 수 없어.
주 전력망을 아직 확인하지 못했어.
지금은 전기가 얼마나 들어오는지 모르겠어.
#say.progress
목표까지 {n}%쯤 왔어.
목표 진행률은 {n}%야.
목표까지 {n}% 왔어. 다른 일이 더 급해?
> 목표를 바꿀래 [goal] = 동료 창에서 내 목표를 다시 고르면 돼.
> 잠깐 와 줘 [come] = 그래. 잠깐 갈게.
> 그대로 해 [work] = 응. 지금 목표대로 계속할게.
이번 목표는 {n}% 했어.
목표 진행률은 {n}%야. 얼마나 더 걸릴지는 모르겠어.
목표 진행률이 {n}%야. 목표를 바꿀 거야?
> 바꾸자 [goal] = 동료 창에서 새 목표를 고르면 돼.
> 계속하자 [work] = 그래. 지금 목표를 그대로 이어 갈게.
지금 목표는 {n}%까지 왔어.
목표 진행률은 {n}%야. 남은 시간은 아직 모르겠어.
#say.progress.early
목표 진행률이 아직 0%로 보여.
지금 목표는 아직 0%야.
목표까지 아직 1%도 안 됐어.
진행률은 0%야. 얼마나 걸릴지는 아직 모르겠어.
목표 진행률은 아직 1% 미만이야.
목표까지 아직 1%가 안 돼. 이제 시작이야.
진행률은 아직 0%로 나와.
목표까지 얼마나 했는지 보니 아직 0%네.
#say.progress.none
지금은 따로 맡은 목표가 없어.
아직 정해진 목표가 없어. 하나 골라 줄래?
> 일 정할게 [goal] = 동료 창을 열었어. 내 목표를 고를 수 있어.
> 아직 안 정했어 = 그래. 목표는 나중에 정해도 돼.
> 나중에 하자 [later] = 그래. 목표 얘기는 나중에 할게.
목표를 정해야 얼마나 했는지 말해 줄 수 있어.
지금은 내가 알아서 하는 중이라 따로 목표가 없어.
맡은 목표가 없어. 동료 창에서 정해 주면 돼.
맡은 목표가 없는데, 지금 정할래?
> 그래 [goal] = 동료 창에 목표를 고르는 화면을 열었어.
> 일단 쉬어 [rest] = 그래. 쉬고 있을게.
지금은 정해 둔 목표가 없어.
> 일 맡길게 [goal] = 동료 창에서 내가 맡을 일을 고를 수 있어.
> 같이 걷자 [follow] = 응. 네가 가는 쪽으로 따라갈게.
#say.thanks
별말을.
응. 뭘 이런 걸로.
할 일 한 거야.
됐어. 서로 돕는 거지.
그래. 너도 수고했어.
나도 고마워.
그 정도는 같이 해야지.
고맙다는 말을 들으니 기분 좋네.
또 맡길 일 있어?
> 하나 있어 [goal] = 맡길 일은 동료 창에서 정하면 돼.
> 지금은 없어 = 지금은 더 맡길 일이 없구나.
둘이 하는 일이잖아.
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
응. 이제 다시 일할게.
응. 아까 하던 데부터 할게.
그래. 일할 시간이네.
하던 거 마저 할게.
쉬는 시간 끝이네. 다시 일할게.
#say.busy
지금도 일하는 중이야.
응. 아까부터 작업 중이었어.
응. 지금 하던 작업을 계속할게.
이미 일하는 중이야. 목표를 바꿀까?
> 바꿀래 [goal] = 동료 창에서 목표를 바꿀 수 있게 열어 뒀어.
> 계속해 [work] = 그래. 지금 작업을 계속할게.
안 쉬고 일하는 중이야.
일은 이미 시작했어. 계속할게.
일하는 중이야. 넌 어때?
> 나도 바빠 = 그래. 서로 힘내자.
> 좀 도와줘 [goal] = 동료 창에서 내가 도울 일을 정할 수 있어.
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
지금은 새 일감을 기다리는 중
할 일 찾는 중
작업 대기 중
일을 시작할 때까지 대기 중
#now.pause
쉬는 중
작업 일시 정지
잠시 휴식 중
다시 시작할 때까지 대기 중
작업 멈춤
일시 정지 중
#now.done
목표 달성
작업 완료
부탁받은 일 완료
담당 작업 완료
이번 목표 완료
목표 달성 완료
#now.landing
착륙하는 중
땅으로 내려가는 중
현장에 착륙하는 중
착륙 준비 중
착륙하려고 고도 낮추는 중
착륙할 곳에 접근 중
#now.flying
현장으로 날아가는 중
날아서 이동 중
날아가는 중
목적지까지 날아가는 중
비행 중
목적지로 비행 중
#now.detour
길을 돌아가는 중
막힌 길을 피하는 중
다른 길로 가는 중
막힌 곳을 돌아서 목적지로 가는 중
갈 길을 바꾸는 중
곧장 갈 수 없어 우회하는 중
#now.refuel
연료 채우는 중
연료 보충 중
연료 챙기는 중
연료칸을 채우는 중
에너지 보충 중
연료 보충 작업 중
#now.fuelwait
연료 저장고에 연료가 들어오길 기다리는 중
연료를 받을 때까지 대기 중
저장고에서 연료를 꺼낼 수 있을 때까지 대기 중
필요한 만큼 연료가 모이길 기다리는 중
연료가 모자라서 다음 작업 대기 중
저장고에 연료가 모이면 꺼낼 예정
#now.parts
{item}에 쓸 부품 받는 중
화물 정거장에서 {item}에 쓸 부품을 가방에 담는 중
{item}에 필요한 부품을 화물 정거장에서 모으는 중
{item}에 쓸 부품을 받아서 따로 챙기는 중
{item}에 쓸 부품을 직접 가져오는 중
{item}에 쓸 부품을 필요한 만큼 받는 중
#now.partwalk
{item}에 쓸 부품을 받으러 가는 중
{item}에 필요한 부품이 있는 곳으로 가는 중
{item}에 쓸 부품을 직접 가져오려고 이동 중
{item}에 필요한 부품을 받으러 화물 정거장으로 가는 중
{item} 준비에 필요한 부품을 모으러 가는 중
{item}에 쓸 부품을 찾으러 화물 정거장에 접근 중
#now.pickup
{item} 챙기는 중
재료 챙기는 중
가져갈 물건을 챙기는 중
필요한 물건 꺼내는 중
필요 물품 수령 중
재료 수령 중
#now.pickupwalk
{item} 가지러 가는 중
재료 가지러 가는 중
물건 받으러 가는 중
재료 있는 곳으로 이동 중
필요한 물건 가지러 가는 중
물품 수령 장소로 이동 중
#now.waititem
{item} 기다리는 중
재료 기다리는 중
모자란 재료 기다리는 중
{item:이} 더 필요해서 기다리는 중
재료 도착 대기 중
{item:을} 받기 전까지 대기 중
#now.waitbox
저장고에 물건이 들어오길 기다리는 중
저장고에 {item:이} 들어오길 기다리는 중
{item:을} 저장고에서 꺼낼 수 있을 때까지 대기 중
저장고에 필요한 만큼 {item:이} 모이길 기다리는 중
저장고에 {item:이} 모자라서 대기 중
저장고에서 가져갈 {item:을} 기다리는 중
#now.expand
{item:을} 더 많이 공급할 준비 중
{item} 공급을 늘리려고 공장 확장 중
생산량을 늘리려고 설비를 더 짓는 중
{item:이} 모자라서 생산 설비를 늘리는 중
{item} 공급에 쓸 설비를 더 놓는 중
{item:을} 더 빨리 공급하려고 생산 시설 확장 중
#now.checkrun
만든 물건이 잘 들어오는지 확인 중
저장고에 제품이 들어왔는지 보는 중
제품이 제대로 오는지 확인 중
제품이 제때 도착하는지 살피는 중
생산한 물건을 받을 수 있는지 확인 중
제품이 쌓이기 시작했는지 보는 중
#now.gather
주변에서 필요한 재료 모으는 중
재료 캐는 중
직접 채집하는 중
주변에서 재료를 캐는 중
필요한 재료를 손으로 캐는 중
공장 대신 직접 재료를 구하는 중
#now.gatherfuel
연료 구하는 중
연료 직접 수집 중
연료 수집 중
연료로 쓸 재료 모으는 중
움직일 때 쓸 연료 모으는 중
쓸 연료 확보 중
#now.mine
광석 캐는 중
광맥에서 캐는 중
광석 모으는 중
직접 광석을 캐는 중
광석 채취 중
광맥에서 광석 채취 중
#now.carrycube
큐브 나르는 중
연구할 큐브 옮기는 중
연구에 쓸 큐브를 직접 가져가는 중
연구 재료 운반 중
큐브 운반 중
큐브를 들고 연구소로 가는 중
#now.carry
필요한 물건을 직접 나르는 중
재료 나르는 중
짐을 옮기는 중
필요한 곳으로 물품 운반 중
재료 들고 이동 중
가방에 든 재료를 가져다주는 중
#now.walkpickup
재료 챙기러 걸어가는 중
물건 가지러 걷는 중
물건 가지러 가는 중
재료 있는 쪽으로 가는 중
짐 찾으러 가는 중
재료 수령 장소로 걸어서 이동 중
#now.walksite
작업할 곳으로 가는 중
지을 자리로 이동 중
건물 놓으러 걸어가는 중
공사할 곳으로 가는 중
작업 현장으로 이동 중
건설 현장까지 도보 이동 중
#now.walk
일할 곳을 향해 이동 중
목적지로 이동 중
작업 장소로 가는 길
목적지로 가는 중
이동 중
다음 작업 장소로 이동 중
#now.sitewait
건물 놓을 곳을 다시 찾기 전에 대기 중
건물을 지을 자리가 없어 잠시 기다리는 중
공장 터를 못 정해서 공사 시작 전 대기 중
건물 자리를 다시 볼 때까지 공사 보류 중
건물 지을 자리 찾기를 잠시 미룬 상태
건물을 놓을 만한 곳이 있는지 다시 볼 예정
#now.siteblocked
막힌 자리를 다시 확인하는 중
지을 자리에 장애물 있음
지을 자리가 막힘
지을 자리 다시 확인 중
건설 장애물 확인 중
건설 예정지 장애물 확인 중
#now.polemove
전기를 연결하려고 테슬라 타워 자리 바꾸는 중
테슬라 타워 위치 조정 중
테슬라 타워를 놓을 위치 고르는 중
테슬라 타워끼리 닿도록 자리 조정 중
전력 설비 위치 변경 중
테슬라 타워를 놓을 다른 자리 찾는 중
#now.sitecheck
지을 자리 찾는 중
건물 위치 검토 중
쓸 만한 땅을 찾는 중
주변에 빈 곳이 있나 살피는 중
놓을 자리 확인 중
건설 가능 여부 확인 중
#now.siteminer
채굴할 자리 찾는 중
광맥을 살피는 중
채굴기 놓을 곳을 찾는 중
광석 캘 자리 확인 중
광산 지을 자리 확인 중
채굴 위치 검토 중
#now.build
필요한 기계를 설치하는 중
설비 짓는 중
건물 올리는 중
필요한 설비를 세우는 중
공사 중
공장에 쓸 건물 짓는 중
#now.craft
{item} 만드는 중
{item:을} 손으로 만드는 중
직접 만드는 중
메카에서 {item} 제작 중
필요한 물건을 직접 만드는 중
{item} 직접 제작 중
#now.stock
건설에 쓸 물건이 있는지 확인 중
공장에 쓸 재료 챙기는 중
모자란 재료가 있는지 확인 중
남은 재료가 몇 개인지 세는 중
쓸 수 있는 재료 확인 중
가진 재료가 충분한지 살피는 중
#now.power
공장에 전기를 댈 준비 중
전기가 충분한지 살피는 중
기계에 전기가 들어오는지 확인 중
발전기와 전력망 살피는 중
전기가 모자란 곳이 있는지 확인 중
공장에서 쓸 전력 확보 중
#now.connect
공장에 재료가 들어오도록 설비를 잇는 중
물건을 보낼 곳과 받을 곳을 연결하는 중
재료가 들어올 곳을 생산 설비에 연결하는 중
물건을 나르기 위해 설비 사이를 잇는 중
생산한 물건이 갈 곳까지 연결하는 중
설비 간 운송 경로 연결 중
#now.route
길 찾는 중
지나갈 길을 살피는 중
벨트 놓을 길 찾는 중
설비를 어디로 이어 갈지 살피는 중
경로 확인 중
설비 사이를 이을 길 찾는 중
#now.cube
연구에 필요한 큐브 챙기는 중
연구용 큐브 준비 중
큐브가 모자라지 않은지 살피는 중
큐브 확인 중
연구소에서 쓸 큐브 확인 중
연구에 쓸 큐브가 있는지 살피는 중
#now.research
연구 상태 확인 중
연구 진행 상황 확인 중
연구에 필요한 것 챙기는 중
기술 연구가 어디까지 됐는지 보는 중
연구가 잘 되나 살피는 중
연구를 계속할 수 있는지 살피는 중
#now.inbound
들어올 재료를 기다리는 중
물건 도착 대기 중
들어올 물건 기다리는 중
재료 도착 기다리는 중
짐이 올 때까지 대기 중
재료가 들어올 때까지 대기 중
#now.line
공장에서 물건을 만드는 과정 살피는 중
공장에 재료가 잘 들어오는지 보는 중
제품이 잘 나오는지 확인 중
공장 생산 설비 살피는 중
필요한 만큼 생산되는지 확인 중
물건을 만들어 보낼 준비 중
#now.prepare
공사에 필요한 것 챙기는 중
건물을 지을 준비 중
건물 놓을 자리 살피는 중
공사가 어디까지 됐는지 확인 중
건설 준비 작업 중
설비를 지을 수 있는지 확인 중
#now.next
지금 맡은 일 진행 중
부탁받은 일 처리 중
현재 목표를 위해 일하는 중
하던 일 이어 가는 중
담당 작업 진행 중
목표 달성을 위한 작업 진행 중
#now.remodel
{item} 공장을 고치는 중
기존 공장을 다시 손보는 중
기존 설비 개조 중
공장 배치를 다시 정리하는 중
{item} 생산 설비를 다시 배치하는 중
{item} 공장의 구조를 바꾸는 중
#now.remodeldone
기존 공장 개조 완료
{item} 공장 정비 완료
공장 배치 정리 완료
기존 공장 설비 정비 끝
{item} 생산 설비 정리 완료
공장 구조를 바꾸는 작업 끝
#wish.accept
스피어 공사랑 네 부탁을 같이 진행할게.
스피어 공사 중에도 도울 수 있어. 추가 요청을 받았어.
스피어 공사 틈틈이 네 부탁도 처리할게.
네 부탁도 맡았어. 스피어랑 같이 하려면 좀 걸릴 수 있어.
추가 요청을 받았어. 큰 목표는 여전히 스피어 완공이야.
스피어를 짓는 동안 네가 맡긴 일도 같이 볼게.
스피어 말고도 할 일이 하나 생겼네. 요청 받았어.
#wish.part
부탁한 일을 하려면 {item:이} 더 필요해.
{item:이} 모자라서 네 부탁을 바로 들어주긴 어렵겠어.
네가 맡긴 일에 쓸 {item:이} 부족해.
{item:이} 모자라서 추가로 맡긴 일이 조금 늦어지겠어.
추가 요청에 필요한 {item:을} 아직 다 못 구했어.
{item:을} 더 모아야 네가 맡긴 일을 마칠 수 있겠네.
#wish.ready
{item} 챙겼어. 건네러 가는 중이야.
{item} 챙겼어. 네게 배달할 준비가 됐어.
{item} 들고 가는 중이야. 네 근처에 가야 줄 수 있어.
네게 줄 {item:은} 챙겨 뒀어.
{item:을} 건넬 준비가 됐어. 모으는 건 끝났네.
배달할 {item:은} 준비됐어.
네 몫으로 챙긴 {item:은} 이제 건네기만 하면 돼.
#wish.delivery
{item} 배달을 멈췄어. 지금까지 건넨 건 {n}개야.
{item} 배달을 다 못 마쳤어. {n}개까지는 전달했어.
{item} 배달을 중단했어. 전부 건네진 못했네.
{item:은} {n}개 건네고 배달을 멈췄어.
배달을 중단했어. 네게 간 {item:은} {n}개야.
네가 맡긴 {item} 배달은 {n}개까지만 했어.
#wish.study
추가로 맡긴 연구는 마치지 못하고 중단했어.
부탁한 연구를 다 못 마쳤어. 연구 목록을 확인해 봐.
스피어 공사 중에 맡긴 연구는 마무리하지 못했어.
추가 요청으로 받은 연구는 끝까지 진행하지 못했어.
네가 맡긴 연구는 중간에 멈췄어. 완료하진 못했네.
내가 맡았던 추가 연구는 마치기 전에 중단했어.
#wish.short
{item:을} 더 못 구해서 부탁한 수량을 다 못 채웠어.
{item:을} 더 구하기 어렵네. 이번엔 여기까지만 모을게.
{item} 수집을 멈췄어. 주문한 양을 다 못 모았네.
{item:을} 원하는 만큼 모으기 어려워서 중단했어.
네가 요청한 수량만큼 {item:을} 구하지 못했어.
{item:은} 다 모으지 못하고 그만뒀어.
#wish.rows
{item} 생산 설비 확장을 마치지 못하고 멈췄어.
{item} 공장 확장을 중단했어. 목표량을 채웠는지는 모르겠어.
{item} 공장을 더 늘리는 일은 중단했어.
추가로 맡긴 {item} 공장 확장은 중간에 멈췄어.
{item} 만드는 공장을 더 짓는 일은 도중에 그만뒀어.
네가 요청한 {item} 공장 확장은 끝까지 못 했어.
#wish.cancel
추가로 맡긴 일은 목록에서 뺐어.
추가 요청을 취소했어. 스피어 공사는 그대로야.
추가 요청은 취소했어. 스피어 목표는 남아 있어.
추가로 맡았던 일을 취소했어.
요청을 지웠어. 스피어 계획은 남아 있어.
스피어 말고 따로 맡긴 일은 취소됐어.
#order.side
스피어는 잠깐 멈추고 새로 맡긴 일부터 할게.
새 목표를 받았어. 스피어 공사는 잠깐 미뤄 둘게.
스피어 공사는 잠깐 멈출게. 지은 건 그대로 있어.
새로 맡긴 일부터 할게. 스피어 공사는 잠시 미뤘어.
스피어는 어디 안 가. 이번 주문부터 처리할게.
급한 게 먼저지. 스피어는 나중에 이어서 할게.
새로 맡긴 일이 먼저야. 스피어는 나중에 이어서 할게.
#order.back
다시 스피어 공사를 맡을게.
하던 스피어 마저 할게.
스피어를 아까 멈춘 데부터 다시 지을게.
잠시 멈췄던 스피어 공사를 재개할게.
잠깐 미뤄 둔 다이슨 스피어 공사를 다시 시작할게.
그럼 스피어 이어서 할게.
다시 스피어를 짓는 게 내 목표야.
#hand.over
여기 {item:이야}. 세어 봐도 돼.
주문한 {item} 중에 {n}개 건넸어.
가져온 {item:을} 네 가방에 옮겼어.
가져왔어. {item} {n}개.
{item} {n}개 건넸어. 더 볼 게 있어?
> 다음 주문 [goal] = 동료 창에서 다음에 모아 올 물건을 정해 줘.
> 가방 좀 보자 [trade] = 물건 교환 창에 네 가방이랑 내 가방이 같이 나와.
> 다 됐어 = 응. 방금 건넨 {item:은} {n}개야.
{item} {n}개 네 가방에 넣었어.
{item} 네 가방에 넣어 뒀어.
{item} 건넸어. 바로 써도 돼.
{item:을} 건넸어. 내 가방이 좀 가벼워졌네.
네 가방에 {item} 자리 있었네. {n}개 옮겼어.
{item} {n}개 옮겼어. 네 가방에서 바로 쓸 수 있어.
#hand.full
네 가방에 자리가 모자라서 {item:을} 다 못 줬어.
남은 {item:을} 받으려면 네 가방에 여유가 필요해.
네 가방에 여유가 없어서 {item} 배달이 막혔어.
{item:을} 건네려는데 네 가방에 자리가 부족해.
네 가방에 안 들어간 {item:은} 내가 들고 있어.
{item:을} 다 받으려면 네 가방에 자리가 더 있어야 해.
{item:은} 네 가방에 자리가 나야 더 건넬 수 있어.
#hand.far
{item} 챙겨 놨어. 만나면 줄게.
{item:은} 같은 행성에 있을 때 줄게.
둘 다 땅에 내려와 있어야 {item:을} 줄 수 있어.
만날 수 있게 되면 {item} 가져갈게.
{item} 배달은 좀 미룰게. 지금은 만날 수가 없어.
만날 때까지 {item:은} 내가 갖고 있을게.
{item} 주려는데 네가 너무 멀리 있어.
{item} 들고 기다릴게. 천천히 와.
{item:을} 건네려면 네 곁까지 가야 해.
#launch.layer
다이슨 스피어 설계에 맞춰 로켓 발사 계획을 다시 짰어.
스피어 설계를 보고 로켓을 보낼 곳을 다시 정했어.
스피어를 지을 층에 맞춰 발사 계획을 바꿨어.
스피어 설계에 맞춰 발사 계획을 고쳤어. 바로 쏠 수 있을지는 몰라.
스피어 설계가 바뀌어서 발사 계획을 새로 잡았어.
로켓 보낼 곳을 스피어 설계에 맞춰 바꿨어.
로켓 발사 순서를 새 스피어 설계에 맞춰 다시 봤어.
#launch.wait
스피어 설계가 내 계획이랑 안 맞아서 발사를 멈췄어.
발사를 잠깐 멈췄어. 스피어 설계부터 확인해야 해.
발사를 멈췄어. 스피어 설계 한번 볼래?
> 지금 보자 [sphere] = 응. 설계 화면 열었어.
> 잠시 뒤에 [later] = 그래. 당분간 설계 얘긴 미룰게.
이대로는 로켓을 못 쏴. 스피어 화면 열어 줄까?
> 열어 봐 [sphere] = 응. 설계된 층이랑 노드를 확인해 봐.
> 됐어 [later] = 알았어. 발사 얘기는 나중에 할게.
발사하려는데 문제가 생겼어. 동료 창에 적어 놨어.
로켓 발사를 미뤘어. 스피어 설계를 확인할까?
> 내가 볼게 [sphere] = 스피어 설계 화면을 열었어. 층과 노드를 확인할 수 있어.
> 다음에 [later] = 그래. 설계 확인은 잠시 미룰게.
발사를 미뤘어. 스피어 설계에서 층이랑 노드를 볼까?
> 같이 보자 [sphere] = 스피어 설계 창에서 층이랑 노드를 볼 수 있어.
> 나중에 [later] = 응. 당분간 발사 계획은 다시 안 물어볼게.
#bag.full
내 가방에 자리가 모자라. 짐 좀 나눠 들래?
> 짐 덜어 줄게 [trade] = 내 가방에서 가져갈 물건을 골라 줘.
> 이따가 = 응. 짐 정리는 나중에 하자.
내 가방에 더 넣을 데가 없네.
내 가방에 다 들어가진 않겠어.
이번 짐을 다 넣기엔 내 가방에 자리가 부족하네.
내 가방에 더 넣을 자리가 없어. 짐이 꽤 많네.
다 받아 두기엔 내 가방이 좀 작네.
내 가방에 짐을 더 넣으려면 뭘 좀 꺼내야겠어.
#bag.stow
{item} {n}개는 내 저장고에 뒀어.
내 저장고에 {item} {n}개 넣었어.
{item} {n}개, 내 상자에 넣어 놨어.
가방에서 내 저장고로 {item} {n}개 옮겼어.
{item} {n}개는 나중에 쓰려고 내 상자에 뒀어.
가방이 무거워서 {item} {n}개는 내 상자에 뒀어.
가방이 무거워서 {item} {n}개를 내 상자에 넣었어.
{item} {n}개는 당장 안 쓰니까 내 상자에 넣어 뒀어.
#now.site
빈 땅 찾는 중
건설 위치 확인 중
공장 지을 자리 검토 중
지을 수 있는 자리 확인 중
빈자리 찾는 중
건설 후보지 탐색 중
#cube
큐브가 나왔어. {item:이야}.
{item:이} 나왔어. 이제 연구에 쓸 수 있겠네.
처음 보는 색이네. {item:이야}.
{item} 생산을 시작했네. 연구에 쓸 수 있겠어.
{item} 생산 기록이 처음으로 잡혔어.
{item} 생산 기록이 생겼네. 연구에 쓸 수 있겠어.
{item:이} 나왔어. 이제 연구소에 넣을 수 있겠네.
#player.build.other
이번엔 {what:을} 놓네.
뭐 놓나 했더니 {what:이네}.
{what:을} 지을 자리부터 잡는구나.
이번에 지을 건 {what:이네}.
{what} 놓기 좋은 자리네.
{what:은} 지금 고른 자리가 편해?
> 편해 = 그럼 잘 골랐네.
> 시험 중이야 = 그래. 아니면 옮기면 되지.
이 근처를 새로 꾸미는 거야?
> 전부 바꿀래 = 그럼 꽤 바빠지겠네.
> 여기만 = 그래. 하나씩 하면 되지.
{what:을} 놓으려고 주변 건물도 옮길 거야?
> 그대로 둘래 = 그럼 주변 건물은 옮길 필요가 없겠네.
> 좀 옮길 거야 = {what} 놓을 자리를 좀 더 넓히려는 거구나.
{what} 들어설 자리구나. 구경 좀 할게.
#first.other
첫 {item:이네}. 이런 것도 짓는구나.
{item} 처음 놓네. 옆에는 뭐 지을 거야?
> 같은 거 하나 더 = 나란히 두면 보기 좋지.
> 비워 둘래 = 그래. 지나다닐 길도 있어야지.
{item:을} 지은 걸 처음 봤어.
{item:이} 이렇게 생겼구나.
{item} 지었네. 앞으로 자주 보겠다.
{item:이} 생겼네. 처음 보는 설비가 하나 늘었어.
#bench.hand
{item} {n}개는 내가 직접 만들게.
{item:은} 직접 만들게. 조립기를 기다리는 것보다 낫겠어.
{item} {n}개는 조립기 대신 손으로 만들기로 했어.
이번 {item} {n}개는 조립기를 안 쓰고 직접 만들게.
{item} {n}개를 손으로 만들려니 조립기가 아쉽네.
{item} {n}개를 직접 만들려면 시간이 좀 걸리겠어.
이번 {item} {n}개는 조립기에 안 맡기고 직접 만들게.
{item:은} 내가 손으로 만들기로 했어. {n}개야.
조립기 대신 내 메카로 {item} {n}개를 만들려고 해.
직접 만들어야 할 건 {item} {n}개야. 조립기는 안 쓸게.
{item} {n}개는 이번에 내 손을 거치겠네.
{item:은} 조립기를 쓰지 않고 내가 손으로 만들게.
#belt.long.start
{item} 공장에 재료를 보낼 벨트가 총 {n}개 필요해.
{item} 공장으로 재료를 보낼 벨트를 길게 깔 거야.
{item} 공장에 깔 재료 운송용 벨트가 다 합쳐서 {n}칸이야.
{item} 공장까지 벨트가 {n}칸이나 필요해.
{item} 공장에 벨트를 {n}개 깔려면 꽤 걸리겠네.
{item} 공장에 재료를 대려면 벨트만 {n}칸이네.
{item} 공장까지 재료 옮기는 길이 꽤 길어.
{item} 공장에 깔 벨트를 세어 보니 {n}개야.
{item} 공장에 재료를 보낼 길을 정했어. 벨트 {n}칸이야.
{item} 공장으로 들어갈 벨트부터 길게 이을게.
{item} 공장으로 재료 나를 길이 멀어서 벨트를 많이 쓰겠어.
{item} 만들 자리는 잡았는데 재료가 꽤 멀리 있네.
#belt.long.done
{item} 공장으로 재료를 보낼 벨트를 다 깔았어.
{item} 재료 나르는 벨트 다 깔았어. {n}칸이야.
{item} 공장까지 벨트 {n}칸을 이었어.
{item} 공장에 재료 보낼 벨트를 총 {n}칸 깔았어.
{item} 공장에 벨트를 {n}개나 깔았어. 끝까지 걸으면 꽤 멀겠네.
벨트가 {n}칸이라니. {item} 하나 만들기 힘드네.
{item} 공장으로 들어가는 긴 벨트는 다 이었어.
{item} 재료를 나르려고 벨트만 {n}개 썼어.
재료가 {item} 공장까지 갈 길은 다 깔아 놨어.
{item} 공장에 재료가 들어갈 길을 냈어. 전부 {n}칸이야.
{item} 공장까지 벨트를 잇고 보니 꽤 머네.
벨트 {n}칸 깔아서 {item} 공장에 재료 들어갈 길을 냈어.
#stuck.again
{item} 작업이 막혀서 다시 시도할게.
공사가 한참 안 풀려서 건설 계획을 다시 세울게.
공장 짓다가 막혔어. 공사를 다시 시도할게.
{item} 공사가 좀 꼬였어. 다시 해 볼게.
{item} 공사가 계속 제자리야. 계획부터 다시 볼게.
{item} 작업이 한참째 제자리야. 다른 방법을 찾아봐야겠어.
{item} 만드는 일이 안 풀려서 다시 시도해 볼게.
공사가 안 풀리네. 계획부터 다시 볼게.
{item} 공장을 짓다가 막혀서 다시 해 보려고 해.
공장 짓는 게 늦어지고 있어. 이번엔 다시 시도해 볼게.
{item} 쪽 공사를 다시 시도할 때가 됐네.
공사가 자꾸 막히네. 다시 계획을 잡아 볼게.
#stuck.leave
공사를 다시 시도했는데 또 막혔어. 일단 멈췄어.
{item} 작업을 다시 해 봤는데 또 막혀서 멈췄어.
공사가 두 번이나 막혀서 일단 중단했어.
{item} 공사는 또 막혔어. 좀 미뤄 둘게.
{item} 공사는 다시 해도 안 되네. 나중에 다시 볼게.
다시 시도한 공사가 막혀서 작업을 멈췄어.
#kit.collect
화물 정거장에서 {item:을} 직접 가져왔어.
{item:은} 새로 만들 필요가 없었어. 화물 정거장에 남아 있더라.
공사에 쓸 {item:을} 화물 정거장에서 챙겼어.
화물 정거장에서 {item:을} 꺼냈어. 화물 드론을 기다릴 필요가 없었네.
모자라던 {item:을} 화물 정거장에서 보충했어.
{item:을} 화물 정거장에서 꺼내 내 가방에 넣었어.
#repair.refused
수리할 곳 중에 {item:을} 못 놓은 자리가 있어.
{item:을} 다 못 놓아서 남은 설비만 써야겠어.
공장에 {item:이} 빠진 곳이 있어. 생산량이 줄 수도 있겠네.
{item:을} 원래 자리에 다 놓진 못했어.
{item:을} 못 놓은 곳은 이번 복구에서 뺐어.
원래 자리에 {item:을} 놓지 못해서 복구할 범위를 줄였어.
#ground.given
네가 치운 공장에 설비 {n}개가 남았네.
철거한 공장에 아직 설비가 {n}개 남아 있어.
공장을 일부 철거해서 지금은 설비 {n}개가 남았어.
공장에 남은 설비 {n}개를 치우려면 시간이 좀 걸리겠어.
철거하던 공장에 남은 설비를 세어 보니 {n}개야.
공장을 걷어 낸 자리에 아직 설비가 {n}개 있네.
#bench.start
조립기에 {item} {n}개를 맡겼어.
직접 만들기엔 많아서 {item} {n}개를 조립기에 맡겼어.
조립기에 {item} 제작을 맡겼어.
{item} 만드는 건 내 조립기에 맡겼어.
이번 {item:은} 조립기로 만들기 시작했어.
{item:이} {n}개나 필요해서 조립기를 쓰기로 했어.
{item:은} 조립기에 맡겼어. 손으로 만들 일은 덜었네.
조립기에 재료를 넣었어. 이번엔 {item} {n}개야.
조립기에서 {item} 나올 때까지 좀 기다려야 해.
조립기에 {item} 만들 재료를 넣어 뒀어.
조립기에 {item} {n}개를 만들 재료를 넣었어.
{item} {n}개를 조립기에 맡겼어. 손으로 만들면 오래 걸리겠네.
조립기에서 {item} {n}개를 만들기 시작했어.
내가 손으로 만드는 대신 조립기에 {item:을} 맡겼어.
내 조립기에 {item} {n}개를 맡겼어.
이번엔 조립기로 {item} {n}개를 만들기로 했어.
#bench.done
조립기에서 {item} 챙겼어.
조립기에서 {item} {n}개 받았어. 이제 쓸 수 있겠네.
조립기에서 꺼낸 {item:은} 모두 {n}개야.
조립기에서 {item:을} 만들었어. 손이 좀 덜 갔네.
조립기에서 {item:을} 꺼냈어. 나르는 건 내 몫이네.
조립기에서 {item} {n}개를 꺼내 왔어.
{item:은} 조립기에서 받아 왔어. {n}개야.
이번에 조립기에서 챙긴 건 {item:이야}.
{item} {n}개, 조립기에서 내 가방으로 옮겼어.
조립기에 맡긴 {item:을} 찾아왔어.
{item:은} 조립기에서 받아서 손으로 만들 수고를 덜었네.
조립기로 만든 {item} {n}개를 챙겼어.
조립기에서 나온 {item:은} 내가 챙겼어.
#bench.none
조립기 놓을 데를 못 찾았어.
이번엔 제작용 조립기를 놓을 자리가 마땅치 않네.
조립기 자리를 못 찾았어. 손으로 만들 수도 있겠네.
조립기를 놓을 자리는 아직 못 찾았어.
이번에 살펴본 곳엔 조립기 놓을 데가 없었어.
자리가 없어서 조립기는 일단 미뤘어.
조립기 놓을 만한 빈터가 안 보이네.
빈터를 찾아봤는데 조립기를 놓을 곳이 마땅치 않아.
조립기를 쓸 만한 빈터가 없네.
이번에 살펴본 땅엔 조립기가 안 들어가겠어.
조립기를 놓을 만한 자리가 아직 안 보이네.
지금 자리엔 조립기를 놓기 어렵겠어.
#stock.refill
저장고에 모자라던 {item:을} {n}개 보탰어.
저장고에 {item} 보충했어. 내 가방에서 {n}개 꺼냈어.
{item:이} 떨어져 가길래 저장고에 좀 채워 뒀어.
{item:은} 저장고에 채워 놨어. 이제 꺼내 쓰기 편할 거야.
내 가방에 있던 {item} {n}개를 저장고에 넣어 뒀어.
{item} 저장고를 채워 뒀어. 얼마나 갈지는 모르겠네.
저장고에 {item:을} 보충했어. 이만하면 한동안 쓰겠지.
저장고에 {item:을} 넣어 두니 가방이 좀 가벼워졌어.
내 가방에서 저장고로 {item} {n}개를 옮겼어.
{item:은} 내가 {n}개 가져다 저장고에 넣었어.
{item} 저장고에 {n}개 더 넣고 왔어.
{item:을} 직접 나르니까 저장고 채우는 데도 손이 가네.
{item:을} 저장고에 좀 보탰어. {n}개야.
#trip.skip
{item:이} 남아 있네. 다른 행성까지 안 가도 되겠어.
다른 행성에 가려고 했는데 {item:이} 충분하네.
{item:은} 남은 걸로 충분해. 멀리 안 가도 돼.
{item:은} 멀리 가서 구할 필요 없겠어.
남은 {item:을} 찾았어. 다른 행성까지 안 날아가도 되겠네.
출발하기 전에 {item} 재고를 봤더니 충분하네. 연료 아꼈다.
다른 행성 가는 건 취소했어. 있는 {item:으로} 되겠네.
떠나기 전에 창고를 봤더니 {item:이} 있네. 안 가도 되겠어.
{item:이} 충분해서 다른 행성에 가지 않기로 했어.
#mine.fuel
{planet} 광산 발전기에 연료가 들어갔어.
{planet} 광산에 남은 {item:은} 발전기와 상자를 합쳐 {n}개야.
{planet} 광산 발전기가 {item:을} 쓰고 있어.
{planet} 광산 발전기에 연료가 들어갔어. 전기가 좀 나오겠네.
{planet} 광산 발전기가 전력망에 연결됐어. 연료도 있어.
{planet} 광산에 둔 소형 핵융합 발전소가 연료를 쓰기 시작했어.
{planet}에선 광산 발전기에 {item:이} 들어간 걸 확인했어.
{planet} 광산의 소형 핵융합 발전소가 전력망에 연결됐어. 연료도 들어갔고.
{planet} 광산에 연료가 들어갔어. 지금은 {n}개 남아 있어.
{planet} 광산 발전기에 {item:을} 넣은 보람이 있네.
{planet} 광산에서 {item} 쓰는 발전소가 돌아가기 시작했어.
{planet} 광산 전력망에 연료를 채운 발전소가 연결됐어.
#mine.refuel
{planet} 광산에 연료 더 넣었어. 지금 {n}개야.
{planet} 광산에 {item} 더 넣었어. 이제 {n}개야.
{planet} 광산에 연료 채워 놨어.
{planet} 광산 연료가 다시 {n}개가 됐어.
{planet} 광산에 들러서 연료 좀 보탰어.
{planet} 광산에서 쓸 {item:을} 더 넣어 뒀어.
이제 {planet} 광산에 연료가 {n}개 있어.
{planet} 광산에 {item:을} 더 두고 왔어.
{planet} 광산에 연료 보탰어. 이번엔 좀 오래 가면 좋겠네.
남은 것까지 합쳐서 {planet} 광산 연료는 {n}개야.
#import.moved
화물 정거장에서 {item} 받는 칸을 옮겼어.
{item:은} 이제 화물 정거장 다른 칸으로 들어와.
화물 정거장 칸이 바뀌어서 {item} 받을 칸을 새로 정했어.
화물 정거장에서 {item:을} 받을 곳을 바꿨어.
{item} 받는 칸이 바뀌었어. 화물 정거장에서 확인해 봐.
화물 정거장에서 {item} 받는 자리를 옮겼어.
#import.reserve
화물 정거장 만들 {item:을} 남겨 두려고 다른 공사를 미뤘어.
{item:은} 우선 화물 정거장 만드는 데 쓸게.
다른 설비까지 지으면 화물 정거장에 쓸 {item:이} 모자라.
{item:이} 빠듯해서 공장을 더 짓는 건 좀 기다려야겠어.
{item:을} 지금 다 쓰면 화물 정거장을 못 지어.
{item} 쓸 곳이 겹쳤어. 화물 정거장이 먼저야.
#import.fetch
{item:은} 직접 가지러 나섰어.
{item} 가지러 다른 행성으로 출발했어.
{item:이} 모자라서 내가 직접 다녀올게.
{item:을} 실어 오려고 행성을 떠났어.
이번에 내가 가지러 가는 건 {item:이야}.
{item} 구하러 가는 중이야. 돌아올 땐 좀 무겁겠네.
#import.leave
{item:이} 모자라서 {planet:으로} 출발했어.
{item} 구하러 {planet:으로} 가는 중이야.
{planet}에 {item} 구하러 출발했어.
{planet}에 {item} 공급을 늘리러 출발했어.
{item} 때문에 {planet}에 다녀올게.
{item} 더 가져오려고 {planet:으로} 떠났어.
{planet} 가는 길이야. {item} 더 필요하거든.
#import.landed
{planet} 화물 정거장에 {item} 재고가 늘었어.
화물 정거장에 {item:이} 아까보다 {n}개 더 있어.
{item} 재고가 {n}개 늘었어. 화물 정거장에서 확인했어.
화물 정거장에 {item:이} 더 쌓였네.
{planet}에서 확인한 {item} 재고가 {n}개 늘었네.
{planet} 화물 정거장에서 {item:을} 세어 보니 {n}개 늘었어.
{planet} 화물 정거장에 {item} 재고가 늘어난 걸 확인했어.
#ships.fetch
{planet}까지 화물선을 보내서 {item:을} 받을 계획이야.
{planet}의 {item:은} 화물선으로 실어 올 계획이야.
{planet}에서 {item:을} 가져올 화물선은 받는 쪽에서 보낼 거야.
{planet}에는 화물선을 안 둬도 돼. 받는 쪽에서 보내면 되니까.
{item:을} 받는 화물 정거장에서 {planet:으로} 화물선을 보낼 계획이야.
{planet}에서 {item} 실어 올 화물선은 받는 쪽에 둘 생각이야.
{planet}에서 {item:을} 실어 오려면 받는 쪽에 화물선을 두면 돼.
{item:을} 받으려고 {planet}에 화물선을 보낼 생각이야.
{planet} 쪽에 화물선을 두는 대신 받을 때마다 보내려고 해.
{planet}의 {item:을} 받을 화물 정거장에 화물선을 둘 계획이야.
{item} 실으러 {planet}까지 갈 화물선은 받는 쪽에서 출발할 거야.
{planet}에서 {item:을} 받을 땐 빈 화물선이 먼저 가겠네.
#skip.row
{item:은} 이미 나오는 양으로 충분하겠어.
{item} 공장은 안 지을게. 이미 충분하네.
{item:이} 이미 있는 줄 모르고 공장을 또 지을 뻔했네.
{item} 공급이 충분해서 공장을 더 짓지 않기로 했어.
{item} 공장을 안 지어도 되니까 땅도 아끼겠네.
{item} 공장은 더 안 지어도 되겠네. 재료를 아꼈어.
{item} 생산 설비는 이번에 더 늘리지 않기로 했어.
#ice.giant
{planet}에 가스를 모을 수 있는 곳이 있어.
가스를 모으려면 {planet:으로} 가면 되겠어.
{planet} 궤도에서 수소를 모을 수 있겠네.
{planet}에서 수소를 구할 수 있겠어.
가스를 모을 행성은 {planet:으로} 정했어.
{planet}에 궤도 수집기를 놓을 만하네.
#ore.short
지금까지 찾은 {item:은} 필요한 양의 {n}%쯤이야.
지금까지 찾은 {item:을} 다 캐도 모자라겠네.
남은 {item} 광맥으로는 모자랄 것 같아.
{item:은} 필요한 양의 {n}%밖에 못 찾았어.
{item} 캘 데를 더 찾아봐야겠어.
계산해 보니 {item:이} 좀 모자라겠어.
{item} 아껴 써야겠어. 광맥이 얼마 안 남았네.
#fireice.use
{item:으로} 그래핀을 만들기로 했어.
그래핀 만드는 방법 중에 {item} 쓰는 걸 골랐어.
이번 그래핀에는 {item:이} 들어가.
{item:을} 그래핀 만드는 데 쓸 수 있겠네.
이번엔 {item:으로} 그래핀을 만들 계획이야.
그래핀 공장에 {item:을} 쓰는 제조법을 골랐어.
#solar.site
{planet}에는 바람이 없어서 풍력은 못 써.
{planet}에선 태양광으로 전기를 얻을 수 있겠어.
{planet}에선 태양 전지 패널을 써 볼 만하겠어.
{planet}에선 풍력 대신 태양광을 쓰는 게 낫겠네.
{planet}에 풍력 발전기를 세워도 전기가 안 나와.
{planet}에 풍력 발전기를 가져가도 돌 바람이 없네.
{planet}엔 바람이 안 불어. 태양 전지 패널 쪽이 낫겠어.
{planet}에선 풍력 발전기를 세워도 안 돌겠네.
{planet}에서 전기를 얻으려면 바람 말고 다른 방법을 써야 해.
{planet}엔 바람이 없어서 풍력 발전기는 쓸 수 없겠어.
{planet}에선 풍력 발전기를 몇 대 놔도 전기가 안 나와.
{planet}에 지을 공장은 풍력으로 돌릴 수 없겠어.
#say.again.what
내 작업을 다시 확인했어. {what}.
지금 이 순간엔 {what}.
다시 확인해 보니 {what}.
방금 확인했어. {what}.
다시 살펴봤어. {what}.
{what}. 내 위치도 볼래?
> 표시해 줘 [mark] = 화면에 내 위치를 표시해 뒀어.
> 일만 궁금했어 = 응. 지금 내 작업은 그게 다야.
응. 지금은 {what}.
지금 다시 확인하니 {what}.
지금 내 작업을 확인했어. {what}.
내가 지금 하는 일은 이래. {what}.
방금 내 상태를 봤어. {what}.
지금 내 작업은 이래. {what}.
내 작업을 다시 보면 {what}.
#say.again.need
{item} {n}개면 돼. 그 이상은 안 줘도 돼.
지금 기다리는 건 {item} {n}개야.
아직도 {item:이} {n}개 모자라.
뭐 하나 주려면 {item:을} 줘. {n}개까지 받을게.
> 지금 건넬게 [give] = 응. {item:은} 필요한 만큼만 받을게.
> 다음에 줄게 [later] = 그럼 {item} 얘기는 다음에 할게.
{item:은} 조금씩 줘도 돼. 다 합쳐서 {n}개야.
> 조금 줄게 [give] = 고마워. {item:은} 조금이라도 도움이 돼.
> 나중에 줄게 [later] = 알았어. {item} 얘긴 잠시 접어 둘게.
내가 찾는 건 {item} {n}개야.
{item:이} {n}개 더 있어야 해.
지금 기준으로 {item} {n}개가 더 있어야 해.
다시 세어 봐도 지금 부족한 건 {item} {n}개야.
내가 지금 기다리는 양은 {item} {n}개야.
{item:을} 더 구해야 해. 지금은 {n}개가 모자라.
{item} {n}개가 더 필요해. 지금 나눠 줄 수 있어?
> 나눠 줄게 [give] = {item:을} 나눠 쓰게 돼서 다행이야.
> 지금은 안 돼 [later] = {item} 얘기는 잠시 접어 둘게.
#say.again.where
지금은 너한테서 {m}미터야.
우리 사이는 {m}미터쯤이야. 움직이면 또 달라져.
같은 행성에 있어. {m}미터쯤 떨어져서.
{planet}에 있어. 너랑 {m}미터쯤 떨어져 있네.
{m}미터야. 나 찾는 중이야?
> 위치 보여 줘 [mark] = 내 위치 표시를 켰어. 화면에서 찾을 수 있을 거야.
> 네가 와 [come] = 알았어. 내가 네 쪽으로 갈게.
우리 사이 거리를 방금 재 보니 {m}미터였어.
찾기 힘들면 위치 표시해 줄까?
> 표시해 줘 [mark] = 내 위치가 보이게 표시를 켰어.
> 네가 와 [come] = 그래. 네가 있는 데로 이동할게.
거리를 다시 재면 {m}미터야. 같은 행성에 있어.
지금 너랑 나 사이의 직선거리는 {m}미터쯤 돼.
다시 보니 너한테서 {m}미터 정도 떨어져 있네.
지금은 {planet}에서 너랑 {m}미터쯤 떨어져 있어.
네 위치 기준으로 {m}미터야. 화면에 표시할까?
> 위치 표시 [mark] = 지금 내가 있는 곳에 표시했어.
> 거리만 볼게 = 그래. 직선거리로 잰 값이야.
#say.again.factory
멈춘 기계 중엔 {what:이} 제일 많아. {n}대야.
> 공장 점검 [inspect] = 다른 설비도 멈췄는지 볼게.
마지막으로 봤을 때 {what} {n}대가 멈춰 있었어.
> 공장 점검 [inspect] = 공장 설비가 계속 멈춰 있는지 볼게.
지난번엔 {what} {n}대가 일을 안 하고 있었어.
> 공장 점검 [inspect] = 공장에서 어디가 막혔는지 살펴볼게.
제일 눈에 띄는 건 멈춰 있는 {what} {n}대야.
> 공장 점검 [inspect] = 공장을 다시 한번 살펴볼게.
멈춰 있는 {what} {n}대부터 보는 게 좋겠어.
> 공장 점검 [inspect] = 멈춘 설비에 무슨 문제가 있나 볼게.
{what} {n}대가 멈춰 있더라. 재료가 부족할 수도 있어.
{what} {n}대가 왜 멈췄는지는 더 봐야겠어.
최근에 본 것 중엔 {what} {n}대가 쉬고 있었어.
내가 확인할 때는 {what} {n}대가 일하지 않고 있었어.
아까 점검한 범위에서는 {what} {n}대가 안 돌아갔어.
멈춰 있던 건 {what:이} {n}대야. 원인은 아직 몰라.
{what} {n}대가 멈춘 걸 봤어. 공장 점검해 볼까?
> 점검해 줘 [inspect] = 공장에서 어디가 멈췄는지 다시 살펴볼게.
#say.again.power
전력을 다시 봤어. 공급률은 {n}%야.
내가 본 전력망은 필요한 전기의 {n}%를 공급해. 다른 곳은 다를 수 있어.
지금 전력 공급률은 {n}%로 찍혀.
주 전력망은 {n}%야. 따로 떨어진 데도 있어?
> 따로 있어 = 따로 있는 전력망은 공급률이 다를 수도 있어.
> 하나로 이었어 = 전력망이 하나라면 그쪽도 같은 공급률이겠네.
필요한 전기의 {n}% 정도가 들어오고 있어.
전력 공급률은 지금 {n}%야. 기계가 켜지면 달라질 수도 있어.
주 전력망의 전력 충족률은 {n}%야.
방금 전력을 확인했어. {n}%야.
지금 확인되는 전력 공급률은 {n}%네.
지금은 필요한 전기의 {n}%를 공급하고 있어.
전력을 다시 확인했어. 필요한 양의 {n}%가 들어와.
내가 보고 있는 주 전력망의 공급률은 {n}%야.
전력 공급률을 다시 읽어 보니 {n}%야.
지금 확인한 전력망에선 필요한 전기의 {n}%가 들어가.
#say.again.progress
진행 상황을 다시 봤어. {n}%야.
지금 목표 진행률은 {n}%로 나와.
목표까지 {n}% 왔어. 목표를 바꾸고 싶어?
> 목표 볼래 [goal] = 동료 창에 지금 목표를 띄웠어. 바꿀 수도 있어.
> 그대로 해 [work] = 그래. 지금 목표를 유지할게.
진행률은 {n}%야. 시간이 얼마나 남았는지는 나도 몰라.
지금 목표의 {n}%쯤 끝냈어. 다른 일을 맡길 거야?
> 목표 고를게 [goal] = 다음 목표를 정할 수 있게 동료 창을 열었어.
> 마저 해 [work] = 그럼 지금 목표대로 계속할게.
목표의 {n}%쯤 마쳤어. 얼마나 더 걸릴지는 모르겠네.
방금 확인한 목표 진행률은 {n}%야.
내 목표를 다시 보니까 {n}%까지 왔네.
지금 완료한 몫은 목표의 {n}%쯤이야.
진행률은 지금 {n}%야. 남은 시간은 잘 모르겠어.
다시 확인한 목표 진행률은 {n}%야.
이번 일은 {n}% 했어. 진행률로만 본 거야.
목표를 얼마나 마쳤나 보니 {n}% 정도네.
#say.again.thanks
나도 고마워. 한 번은 말하고 싶었어.
고맙다는 말은 여러 번 들어도 좋네.
뭘. 같이 짓는 공장이잖아.
다음엔 나도 네 도움 좀 받을게.
아까도 들었어. 그래도 고마워.
말은 잘 못 하지만 나도 고마워.
같이 하니까 나도 편해.
나도 네가 같이 해 줘서 좋아.
또 고맙다고 하니 좀 쑥스럽네.
응. 고맙다는 말은 잘 들었어.
나도 고맙단 말은 아껴 두지 말아야겠네.
두 번이나 인사를 받았네. 이 정도는 같이 해야지.
서로 나눠서 한 일인데 뭘.
#recall.take
아까 네 공장에서 {item:을} 좀 가져왔어.
아까 가져간 {item}, 너도 필요했어?
> 나도 필요해 [trade] = 남은 게 있는지 내 가방을 봐.
> 난 괜찮아 = 다행이네. 나한텐 꽤 급했거든.
아까 네 {item:을} 좀 챙겼어. 나눠 쓰니 편하더라.
아까 네 공장에서 {item} 가져왔어. 고마워.
아까 네 {item:이} 없었으면 한참 찾아다녔을 거야.
아까 네 {item:을} 좀 꺼내 왔어. 같이 쓰니까 편하네.
아까 가져온 {item:은} 네 공장에서 챙긴 거야.
아까 내가 네 공장에서 가져온 건 {item:이야}.
아까 네 공장에 있던 {item:을} 내가 조금 가져왔어.
아까 네 쪽에 {item:이} 있어서 내가 좀 덜어 왔어.
네 공장에서 아까 {item:을} 챙겼어. 덕분에 따로 찾지 않았네.
아까 네 공장에서 {item:을} 가져왔어. 찾던 거였거든.
조금 전에 내가 {item:을} 가져온 곳은 네 공장이야.
#recall.box
아까 상자에 {item} 넣어 뒀어.
{item} 필요하면 상자를 봐. 아까 넣어 뒀어.
{item:은} 아까 상자로 옮겨 놨어.
좀 전에 내가 상자에 {item:을} 넣어 뒀어.
아까 상자에 넣은 {item:은} 너도 써도 돼.
{item:을} 상자에 넣었더니 가방이 좀 가벼워졌어.
조금 전에 {item:을} 상자에 넣고 왔어. 지금은 얼마나 남았나 모르겠네.
아까 내가 상자에 보탠 건 {item:이야}.
{item:은} 아까 상자에 좀 옮겨 뒀어. 벌써 나갔을 수도 있어.
상자에 {item:을} 채워 둔 게 생각나네. 아까 손으로 날랐어.
아까 내 가방에서 상자로 옮긴 건 {item:이야}.
조금 전에 내가 {item:을} 상자에 넣었어. 남은 양은 다시 봐야 해.
#recall.skip
아까 보니까 {item:은} 더 안 늘려도 되겠더라.
아까 {item} 공급량을 보니 생산 설비를 더 지을 필요가 없었어.
아까는 {item:이} 충분해서 더 짓지 않았어.
{item} 생산 설비는 이미 있어서 추가 건설을 건너뛰었어.
{item} 공장을 안 지은 덕분에 땅을 좀 아꼈어.
아까 {item} 공장은 있는 걸 쓰기로 했어.
아까 {item} 생산량을 확인한 덕에 공사 하나 줄었네.
아까 {item} 공장을 더 안 지은 건 그때 공급이 충분해서야.
{item:은} 아까 따져 봤을 땐 더 만들 필요가 없었어.
아까는 {item:이} 모자라지 않아서 증설을 건너뛰었어.
조금 전엔 {item} 공장을 늘리지 않고도 될 만큼 공급이 됐어.
아까 {item} 때문에 새로 공장을 지을 뻔했는데 안 지어도 되더라.
조금 전에는 {item:이} 충분해서 공장 자리를 좀 아꼈어.
#recall.station
아까 우리 화물 정거장끼리 물건을 나눠 썼어.
우리 화물 정거장끼리 화물 드론이 오가니까 보기 좋더라.
아까 네 화물 정거장이랑 내 화물 정거장 사이에 화물 드론이 오갔어.
아까는 화물 정거장 덕에 직접 물건을 나를 필요가 없었네.
네 화물 정거장이랑 내 화물 정거장이 서로 물건을 주고받더라.
아까 화물 정거장을 같이 쓰니까 내가 걸어갈 일이 줄더라.
아까 우리 화물 정거장 사이에 물건이 오간 걸 봤어.
아까 네 화물 정거장 덕분에 짐을 같이 쓸 수 있었어.
좀 전에 화물 정거장끼리 물건을 나눈 건 편하더라.
아까 네 화물 정거장이랑 내 화물 정거장 사이에 짐이 오갔어.
아까 화물 정거장을 같이 쓰니까 짐 나르기 편하더라.
아까 화물 정거장끼리 나눠 쓴 짐은 직접 나를 필요가 없었네.
#recall.repair
아까 빠졌던 {item:을} 내가 다시 놨어.
아까 {item} 쪽 수리는 끝냈어.
아까 내가 {item:을} 고친 거 봤어?
> 봤어 = 수리는 끝났는데 {item} 쪽이 잘 도는지는 아직 몰라.
> 못 봤어 = {item:이} 빠진 자리를 내가 다시 채웠어.
아까 내가 고친 {item:이} 잘 돌아가면 좋겠네.
아까 {item} 쪽 수리를 마칠 수 있어서 다행이었어.
아까 고친 {item} 쪽은 다시 손볼 일이 없으면 좋겠네.
아까 빈자리에 {item:을} 다시 놓아서 수리를 끝냈어.
아까 내가 복구한 설비 중에 {item:이} 있었어.
{item} 근처에서 하던 수리는 조금 전에 마쳤어.
아까 고친 {item} 쪽은 빈자리부터 다시 채웠어.
아까 {item} 근처를 손봤어. 지금도 괜찮을지 궁금하네.
아까 내가 {item:을} 다시 놓아서 복구했어.
#recall.power
아까 전기 모자랐던 거 기억나?
> 기억나 = 그때 전기가 절반 가까이 모자랄까 봐 걱정했어.
> 못 봤어 = 한동안 전기가 많이 모자랐어.
아까 전기가 꽤 모자랐었지.
아까 전기가 돌아와서 한숨 돌렸어.
아까는 전기가 필요한 만큼의 70%도 안 나왔어.
아까 전력이 모자랐을 때 보니 발전기에 여유가 좀 있어야겠더라.
발전기는 전기가 좀 남게 지어 두는 게 좋겠더라.
전기가 모자라면 발전소 연료부터 확인해야겠어.
아까 전력 떨어졌다가 돌아온 거 봤어?
> 보고 있었어 = 좀 조마조마했지.
> 몰랐어 = 전기가 모자랐다가 회복돼서 다행이었어.
아까 전기가 모자랄 때는 발전기 하나도 아쉽더라.
아까 전력이 모자란 걸 보고 나니 발전기 쪽이 신경 쓰여.
전에 전력 공급률이 꽤 내려간 적이 있었지.
아까 주 전력망에 전기가 한참 모자랐었지.
전기가 부족했던 때가 생각나네. 발전기 말고 연료도 중요하더라.
아까 전력이 부족했을 때 기계들이 제 속도를 내기 어려웠겠어.
#player.new
{item} 놨네. 어디에 쓰려고?
> 공장 늘리려고 = 좋지. 많을수록 좋아.
> 시험 삼아서 = 그래. 해 봐야 알지.
이 행성에서 네가 {item} 놓는 건 내 눈엔 처음이네.
{item:이네}. 가까이서 놓는 걸 봤어.
내 옆에 {item:이} 생겼네.
내 근처에 {item:을} 놓으려던 거구나.
네가 방금 바로 옆에 {item:을} 설치했네.
{item} 놓은 자리에 더 지을 생각이야?
> 더 늘릴래 = 그럼 {item} 옆에도 자리가 필요하겠네.
> 이대로 둘래 = 그럼 {item:은} 이만큼이면 되겠네.
너도 {item:을} 짓는구나. 가까이서 잘 보이네.
네가 근처에 {item} 놓는 건 처음 보네.
네가 {item} 짓는 것도 이제 봤네.
가까이서 네가 {item:을} 놓는 걸 처음 봤어.
네가 내 근처에 {item:을} 세운 건 이번이 처음인 것 같아.
#player.ten
{item:을} 벌써 열 개나 놨네.
{item} 같은 설비를 내 근처에만 벌써 열 개 놨네.
방금 놓은 {item:이} 같은 종류로는 열 번째야.
{item} 열 개째네. 더 놓을 거야?
> 더 필요해 = 꽤 크게 짓네.
> 딱 열 개 = 딱 떨어지네.
{item} 열 개까진 손가락으로 셌어. 이제 못 세.
내 근처에서 네가 {item:을} 놓은 게 열 번째네.
{item:이} 열 개 모이니까 제법 공장 같네.
방금 놓은 {item:이} 열 번째야.
내 근처에서 네가 지은 {item:이} 벌써 열 개네.
방금 놓은 게 내가 본 네 열 번째 {item:이야}.
네가 근처에 놓은 {item:을} 세어 봤어. 딱 열 개야.
#player.hundred
네가 {item:을} 백 개나 놨어. 내가 본 것만.
지금 놓은 {item:이} 백 개째야.
{item} 세고 있었는데 벌써 백 개야.
방금 놓은 {item:이} 같은 종류로는 백 번째야.
{item:이} 백 개라니. 공장 한 구역은 되겠다.
{item} 백 개째네. 손 아프겠다.
{item} 같은 설비만 백 개나 놨네. 세다 보니 벌써 세 자리야.
내가 근처에서 본 것만 해도 네가 놓은 {item:이} 백 개야.
네가 근처에 놓은 {item:을} 백 개까지 셌어.
방금 본 게 네가 근처에 지은 {item} 백 개째야.
내 근처에서 지은 것만 쳐도 {item} 백 개네.
#player.belts
벨트를 어디까지 이을 거야?
> 기계 있는 데까지 = 그럼 금방이네.
> 멀리까지 = 벨트 넉넉히 챙겨.
벨트 까는 거 빠르네. 물건이 못 따라오겠다.
벨트 까는 게 꽤 익숙해 보이네.
벨트만 스무 칸 넘게 깔았네.
벨트가 꽤 많이 들어가네.
잠깐 사이에 벨트를 스무 개 넘게 깔았네.
벨트 많이 깔았네. 길게 잇는 중이야?
> 길게 이을 거야 = 벨트 끝에서 시작점이 안 보이겠네.
> 여러 갈래야 = 여러 갈래로 까느라 벨트를 많이 썼구나.
벨트가 길어지네. 어디로 가는 건지 궁금하다.
벨트를 스무 칸 넘게 눈 깜짝할 새에 이었네.
잠깐 사이에 벨트를 꽤 길게 놓았네.
네가 놓은 벨트를 세다가 스무 칸을 넘겼어.
벨트 놓는 속도가 빠르네. 금방 스무 칸을 넘겼어.
좀 전에 벨트만 스무 칸 넘게 깔았네.
네가 벨트 잇는 걸 잠깐 봤는데 벌써 스무 칸이 넘네.
#player.row
{item} 사이 간격이 거의 일정하네.
{item:을} 나란히 놓고 있구나.
{item:이} 반듯하게 놓였네. 자로 잰 것 같아.
{item:을} 어디까지 놓을 거야?
> 여기가 끝 = 방금 놓은 {item}까지구나. 반듯하네.
> 아직 멀어 = {item:을} 더 놓으면 꽤 길어지겠네.
{item:을} 일정한 간격으로 놓네. 다음 자리도 짐작이 가.
{item:을} 일정한 간격으로 놓으니 반듯하네.
{item:이} 나란히 있으니 세기 편하네.
{item:을} 이 간격으로 더 놓을 거야?
> 계속 놓을래 = 다음 {item} 놓을 자리도 짐작이 가네.
> 여기까지 = 그럼 방금 놓은 {item:이} 마지막이네.
{item:을} 나란히 놓으니까 보기 좋네.
방금 놓은 {item:은} 앞에 놓은 거랑 간격이 비슷하네.
{item:을} 쭉 이어서 놓는구나.
{item:을} 거의 같은 간격으로 놓고 있네.
네가 지은 {item:은} 간격이 참 일정하네.
나란히 놓인 {item:을} 보니 네가 어느 쪽으로 짓는지 알겠어.
네가 {item:을} 나란히 지어서 벨트 잇기는 편하겠네.
#player.generator
발전기가 하나 늘었네. 전기 부족이 좀 풀리면 좋겠다.
마침 전기가 좀 모자랐는데 잘됐네.
{item:이} 같은 전력망에서 돌면 전기가 좀 나아지겠네.
전기 모자란 거 보고 짓는 거야?
> 보고 놓았어 = 고마워. 안 그래도 모자랐거든.
> 우연이야 = 그럼 운이 좋았네.
전기가 필요할 때 딱 {item:을} 놓네.
전기가 아직 모자라네. 발전기를 더 지을 거야?
> 더 지을래 = 발전기가 늘면 전기도 좀 넉넉해지겠네.
> 지켜볼래 = 새 발전기가 전기를 얼마나 만드는지부터 보자.
발전기 놨네. 이제 좀 살겠다.
전기가 빠듯한데 마침 {item:을} 지었네.
전기가 모자랐는데 네가 {item:을} 더 놓았네.
네가 놓은 {item:이} 전력 부족에 좀 도움이 되겠어.
전력이 부족한 때에 {item:이} 하나 더 생겼네.
{item:을} 놓았구나. 전기가 필요한 데까지 잘 갔으면 좋겠어.
전기가 모자라던 참에 네가 {item:을} 지었네.
네 {item:이} 전기를 얼마나 보탤지 궁금하네.
#player.box
{item}에는 뭐 넣을 거야?
> 재료 넣으려고 = 그래. 모아 두면 편하지.
> 가방 비울 거야 = 나도 늘 가방이 모자라.
네가 {item:을} 두는 걸 봤어. 짐 정리하기 편하겠네.
물건 넣을 데가 늘었네.
{item} 안에 뭘 넣을지 궁금하네.
{item} 안에 물건을 오래 보관할 거야?
> 응 = 그럼 {item} 안에 꽤 쌓이겠네.
> 잠시만 둘래 = {item} 안에 넣었다가 금방 꺼낼 거구나.
{item} 놓는 거 봤어. 저장할 공간이 늘었네.
{item:이네}. 얼마나 빨리 찰지 궁금하다.
방금 지은 {item}에 뭐가 들어갈지 궁금하네.
{item:이} 생겼네. 물건을 모아 두면 꺼내 쓰기 편하겠다.
근처에 네가 놓은 {item:이} 보이네.
네가 {item:을} 놓았구나. 물건 모아 두기 좋겠어.
네가 바로 근처에 {item:을} 놓았네.
네가 {item:을} 지었네. 뭘 모아 둘지 궁금하네.
가까운 데 {item:을} 놓았네. 찾아오기 좋겠어.
방금 지은 {item:은} 나중에 뭐가 찰지 궁금하네.
#player.upgrade
{item:으로} 바꿨구나.
바로 옆에서 {item:으로} 바꾸는 걸 봤어.
{item:으로} 교체했네. 바꾼 보람이 있으면 좋겠다.
옆에 있는 설비도 {item:으로} 바꿀 거야?
> 전부 바꿀래 = 그럼 재료가 꽤 들겠네.
> 하나만 = 급한 데부터 하는 거지.
근처 설비를 {item:으로} 교체했구나.
{item:으로} 바꾸니 차이가 좀 나?
> 차이 나 = 그럼 {item:으로} 바꾼 보람이 있네.
> 아직 몰라 = {item:을} 좀 더 써 봐야 알겠네.
{item:으로} 바꾸니까 좀 달라 보이네.
방금 {item:으로} 교체하는 거 봤어.
{item:으로} 바꾸는 걸 봤어. 쓰던 자리에 딱 들어가네.
네 설비를 {item:으로} 바꿨네.
방금 교체한 설비는 {item:이네}.
원래 있던 자리에 {item:을} 놓았네.
네가 쓰던 설비가 {item:으로} 바뀌었구나.
근처에 있던 걸 {item:으로} 교체했네.
#player.clear
건물을 스무 개나 치웠네.
짓는 건 오래 걸리는데 부수는 건 금방이네.
네가 설비 {n}개나 치웠네. 자리가 꽤 나겠어.
건물을 많이 치웠네. 새로 지으려고?
> 다시 지을래 = 이번엔 더 잘 나오겠지.
> 빈 땅이 필요해 = 그래. 땅이 있어야 뭘 짓지.
네가 순식간에 설비 {n}개를 걷어 냈네.
철거한 자리엔 새로 지을 거야?
> 새로 지을 거야 = 새로 지으려고 한꺼번에 철거했구나.
> 비워 둘래 = 빈 땅이 있으면 나중에 짓기 편하지.
네가 많이 철거했네. 공장 지을 자리가 생겼겠어.
네가 방금 설비 스무 개를 연달아 걷었네.
네가 스무 개나 철거했네. 빈자리부터 눈에 띄겠어.
네가 잠깐 사이에 설비를 스무 개나 치웠네.
네가 벌써 설비 스무 개를 치웠네. 짓는 것보다 빠르다.
설비 스무 개를 거두는 것도 가방 자리 꽤 들겠어.
네가 설비 스무 개를 치우는 데 십 초도 안 걸린 것 같아.
#player.mine
손으로 직접 캐네.
급하면 손으로 캐는 게 빠르지.
너도 가끔 손으로 캐는구나.
뭐 캐고 있어?
> 광석 = 조금이면 손으로도 되지.
> 땔감 = 연료로 쓸 걸 캐는구나.
광석을 많이 캘 땐 채굴기가 편하지.
손으로 캐다 보면 가방이 금방 차겠네.
지금 손으로 캐는 건 바로 쓸 거야?
> 지금 써 = 방금 캔 걸 바로 쓰는구나.
> 모아 둘래 = 미리 캐 두면 나중에 덜 바쁘겠네.
손으로 캐는 걸 보니 급하게 필요한가 보네.
네가 직접 캐고 있네. 필요한 재료인가 봐.
아까부터 직접 캐는 중이네. 손으로 하면 시간이 좀 걸리지.
네가 손으로 캐는 걸 보니 처음 재료 모으던 생각이 나.
네 메카로 직접 캐고 있구나.
네가 캐는 동안 주변에 뭐가 있나 둘러봤어.
손으로 캐면 가방에 들어오는 게 바로 보이긴 하지.
#player.forge
손으로 만들 게 꽤 밀렸네.
손으로 만드는 게 많네. 조립기에 맡길 수 있으면 편하겠네.
제작 목록이 길던데 다 만들 때까지 뭐 할 거야?
> 자리 보려고 = 좋네. 시간 아끼겠다.
> 그냥 기다려 = 그래. 좀 쉬어.
네 제작 목록을 보니 가방 안에 공장이 따로 없네.
네 제작 목록에 다섯 건 이상 쌓였어.
제작이 다 끝나길 기다리는 중이야?
> 응 = 제작 목록을 보니 좀 기다려야겠네.
> 다른 일도 해 = 제작이 끝날 때까지 다른 일도 하는구나.
손으로 다 만들려면 한참 걸리겠다.
네 메카에 만들 물건이 꽤 밀려 있네.
네가 직접 만들 물건이 다섯 건은 밀렸어.
할 일이 한참 남았네. 네 메카 제작 목록 말이야.
네가 직접 만들 게 다섯 건은 쌓였어. 한동안 바쁘겠네.
네 메카 제작 목록이 길어졌구나. 다 나오려면 좀 걸리겠어.
네가 손으로 만들기로 한 게 한두 건이 아니네.
#player.hover
공중에 떠서 뭐 보고 있어?
> 공장 전체 = 위에서 보면 한눈에 들어오지.
> 너 찾고 있어 [mark] = 위에서 찾기 쉽도록 내 위치 표시를 켰어.
위에서 보면 공장이 다르게 보이지.
공중에 떠 있으면 공장이 한눈에 들어오겠네.
아까 내 근처에서 잠깐 날고 있더라.
위에서 내려다보면 벨트가 어디로 이어지는지 잘 보이겠네.
위에서 날 찾고 있어?
> 응 [mark] = 위에서도 찾기 쉽게 내 위치를 표시할게.
> 다른 거 = 위에서 내려다보면 찾기 쉽겠네.
계속 떠 있으면 에너지가 줄어들어.
내 근처에 네 메카가 떠 있길래 봤어.
내 옆에 떠 있으니 내가 하는 일이 더 잘 보이겠네.
내 근처에 한동안 떠 있네. 위에서 보는 게 편한가 봐.
가까운 데서 날고 있으니 네가 더 커 보여.
내 옆에 떠 있구나. 땅에선 잘 안 보이는 게 있지.
하늘에 뜬 채로 가만히 있네. 에너지도 조금씩 들 텐데.
내 근처에서 공중에 멈춰 있길래 한 번 올려다봤어.
#player.watch
나 짓는 거 구경해?
> 보고 있어 = 내가 짓는 거 보고 있었구나. 아직 공사 중이야.
> 지나가는 길이야 = 그래. 잘 가.
내 옆에서 공사하는 게 잘 보이겠네.
건설 드론이 설비를 다 지을 때까지 좀 걸려.
아직 짓는 중이야. 언제 끝날지는 모르겠네.
공장 지어지는 거 보는 것도 재밌지.
내가 짓는 거 거기서도 잘 보여?
> 잘 보여 = 거기서도 공사하는 모습이 보이는구나.
> 가려져 = 바로 옆인데도 공사하는 게 가려지네.
내가 짓는 공장 구경 중인가 보네.
공사를 마치려면 조금 더 걸려.
내가 짓는 동안 옆에 있네. 설비가 가까이서 잘 보이겠다.
내가 공사하는 데 바로 옆이네. 시야를 가리진 않으면 좋겠어.
내가 짓는 동안 가까이 와 있었구나.
네가 바로 옆에 있으니 평소보다 공사가 느리게 느껴져.
내 공사 현장 가까이에 있네. 일하는 거 보는 중이야?
> 구경 중이야 = 그럼 난 공사 계속할게.
> 쉬었다 해 [rest] = 응. 공사 잠깐 멈추고 쉴게.
#player.still
뭐 기다리는 거 있어?
> 제작 끝나길 = 제작이 끝날 때까지 기다리는구나.
> 너 기다려 [come] = 나 기다렸구나. 네 쪽으로 갈게.
> 그냥 쉬어 = 한참 멈춰 있길래 봤어. 천천히 쉬어.
서 있는 것도 쉬는 거지.
가만히 있네. 생각할 게 많나 봐.
가만히 서 있어도 공장은 돌아가.
한참 서 있네. 자리 비웠나.
네가 내 근처에서 삼 분은 가만히 있었어.
한참 가만히 있네. 내가 옆으로 갈까?
> 이리 와 [come] = 응. 기다리는 네 쪽으로 갈게.
> 괜찮아 = 알았어. 옆으로 안 가도 되겠네.
한동안 안 움직이네. 천천히 쉬어도 돼.
몇 분째 그 자리에 있네. 난 근처에 있어.
한동안 같은 자리네. 메뉴 보고 있으면 은근히 시간이 가더라.
바로 근처에서 가만히 있길래 잠깐 봤어.
삼 분쯤 안 움직였네. 급한 일은 아니길 바라.
네가 한참 제자리에 있구나. 급하게 움직일 것 없어.
한자리에서 오래 있네. 내가 잠깐 일을 멈출까?
> 응 쉬어 [rest] = 일은 잠깐 내려놓고 쉴게.
> 계속해 [work] = 알았어. 내 일은 계속할게.
한참 그 자리에 있네. 내 위치가 궁금하면 화면에 찍어 줄까?
> 표시해 줘 [mark] = 네가 볼 수 있게 내 위치를 찍어 뒀어.
> 괜찮아 = 그럼 위치는 따로 찍지 않을게.
#player.moves
다시 움직이네.
이제 어디로 갈지 정했어?
> 같이 가자 [follow] = 응. 네가 움직이는 대로 뒤따라갈게.
> 아직 몰라 = 목적지는 가면서 정해도 되지.
한참 쉬더니 다시 움직이네.
이제 다시 가는구나.
삼 분 넘게 멈춰 있다가 움직이니 금방 눈에 띄네.
이제 움직이는구나. 같이 갈까?
> 따라와 [follow] = 그래. 지금부터 네 뒤를 따라갈게.
> 혼자 갈게 = 알았어. 이번엔 안 따라갈게.
다시 움직이네. 삼 분 넘게 조용했어.
발소리가 들려서 봤더니 너였네.
한동안 멈춰 있더니 다시 움직이기 시작했네.
한참 같은 자리였는데 이제 자리를 옮기네.
네가 다시 움직이는 게 보이네.
한참 서 있던 네 메카가 움직이네.
움직이기 시작했네. 난 아직 가까이 있어.
아까 서 있던 자리에서 움직였구나.
#player.full
네 가방이 꽉 찼네.
> 짐 좀 보자 [trade] = 내 가방에 자리 있으면 좀 넣어.
> 내가 정리할게 = 그래. 안 쓰는 건 상자에 넣어 둬.
네 가방에 빈칸이 안 보이네.
네 가방에 한 칸도 안 남았네.
네 가방이 꽉 찼네. 상자 하나 놓고 좀 덜어 내.
네 가방에 빈칸이 없어서 새 물건을 받기 어렵겠네.
네 가방이 꽉 찼어. 정리하는 데 좀 걸리겠네.
네 가방이 꽉 찼네. 내 가방도 열어 볼까?
> 열어 봐 [trade] = 내 가방에 네 짐을 옮길 자리가 있나 보자.
> 나중에 = 그래. 가방 정리는 나중에 하자.
네 가방이 가득 찼네. 새 물건을 넣기 어렵겠어.
네 가방이 꽉 찼어. 더 담을 게 있으면 자리부터 봐야겠네.
네 가방에 물건이 가득하네. 정리하는 것도 일이겠다.
네 가방에 새 물건 넣을 자리가 없겠어.
네 가방이 다 찼네. 서로 짐 좀 나눌까?
> 가방 열어 [trade] = 두 가방을 열었어. 옮길 물건을 고르면 돼.
> 내가 정리할게 [later] = 그래. 가방 얘기는 이따 할게.
#coop.same
우리 둘 다 방금 {item:을} 지었네.
네가 놓은 {item:을} 나도 방금 지었어.
거의 동시에 {item:을} 놓았네. 너도 나도.
나도 방금 {item:을} 놨는데 너도 놓네.
{item} 놨네. 우리 둘이 거의 동시에 같은 종류를 지었어.
{item}, 따라 지은 거 아니야. 나도 필요했어.
통했네. 나도 방금 {item} 지었어.
방금 나도 {item:을} 지었어. 필요한 게 같았네.
나도 조금 전에 {item:을} 놨어. 네 쪽에도 필요했구나.
네가 놓은 {item:을} 나도 방금 하나 지었어.
#sky.night
해가 진 지 좀 됐네. 아직 밤이야.
밤에도 할 일은 똑같아.
밤에는 공장 불빛이 더 눈에 띄지.
오늘도 야간 작업이네.
해 진 지 한참 됐는데 네 공사는 계속되네.
공장 소리만 들으면 낮인지 밤인지 모르겠네.
#sky.dawn
해 뜬다. 여긴 아침이야.
이제 밝아서 잘 보이네.
동이 트네. 태양광 발전이 시작될 시간이야.
해가 뜨니 공장 불빛이 좀 덜 눈에 띄네.
아침이네. 해가 지평선 위로 올라왔어.
해가 뜨니까 그림자가 길게 드리우네.
해가 다시 떴네. 이제 그림자가 짧아지겠어.
또 아침이야. 여긴 하루가 참 빨리 가네.
#sky.dusk
여긴 방금 해 졌어.
해가 넘어갔어. 이제 밤이야.
해가 져서 공장 불빛이 더 잘 보이겠네.
오늘 햇빛은 여기까지야.
해 지는 거 순식간이네.
해가 막 넘어갔어. 그늘이 금방 넓어졌네.
해가 졌어. 이제 태양 전지 패널은 잠깐 쉬겠네.
#work.room
공장 지을 자리가 잘 안 나오네.
아직 공장을 지을 자리를 못 찾았어.
공장 지을 자리 찾는 게 오래 걸리네.
공장 놓을 빈터 찾는 데 시간이 꽤 드네.
설비 지을 곳을 찾느라 땅만 보고 있어.
넓어 보이는데 공장을 지으려면 꼭 뭐가 걸려.
공사할 자리가 아직 마땅찮아.
빈 땅이 있어도 설비가 다 들어갈 만큼 넓어야 해.
지을 만한 땅을 찾느라 시간이 좀 걸려.
설비 놓을 자리를 한참 보고 있어. 잘 안 나오네.
공장 들어갈 만한 빈터가 쉽게 안 보여.
건설할 곳을 찾고 있는데 공간이 빠듯하네.
공장 자리 잡는 데 생각보다 오래 걸리고 있어.
설비 놓을 땅을 봐도 딱 맞는 자리가 잘 없어.
#work.detour
앞이 막혀서 조금 돌아갈게.
곧장 가는 길 대신 돌아가고 있어.
길이 막혀서 똑바로는 못 가겠네.
건물을 피해서 가느라 길이 좀 멀어졌어.
길이 막혔네. 좀 돌아가고 있어.
돌아가는 중이야. 가까운 길이 꼭 빠른 건 아니네.
옆으로 좀 돌아가는 중이야.
돌아서 가느라 도착이 좀 늦겠어.
곧장 갈 수가 없어서 다른 길로 가는 중이야.
바로 가는 길이 막혀서 한참 돌아가고 있어.
앞을 지나갈 수 없어서 길을 조금 바꿨어.
가까운 길을 못 써서 가는 데 좀 걸리겠네.
내가 가는 쪽에 걸리는 게 있어서 우회하고 있어.
방향을 틀었어. 곧장 가려니까 자꾸 막히네.
#work.box
저장고에 물건이 들어오길 기다리는 중이야.
저장고에 물건이 들어오길 기다린 지 30초는 됐어.
난 저장고에 물건이 더 들어와야 해. 너도 꺼낼 게 있어?
> 응 = 너도 저장고에서 가져갈 게 있구나.
> 없어 = 그럼 저장고 앞에서 기다리는 건 나뿐이네.
상자에서 가져올 게 아직 덜 모였어.
저장고에 물건이 하나만 더 들어와도 반갑겠네.
난 저장고에 물건이 모이길 기다려. 넌 뭐 해?
> 나도 기다려 = 둘 다 기다리는 중이네. 난 저장고에 물건이 더 들어와야 해.
> 짓고 있어 = 네 공사는 진행 중이구나. 난 아직 물건을 기다려.
저장고에 필요한 만큼 들어오는 걸 기다리고 있어.
물건이 저장고에 모이는 데 시간이 좀 걸리네.
저장고를 보고 있는데 기다리던 양이 아직 안 찼어.
저장고에서 받을 게 있어서 기다리는 중이야.
내가 쓸 물건이 저장고에 들어올 때까지 시간이 좀 있네.
저장고에 물건이 더 들어와야 내 몫을 챙길 수 있어.
#work.wait
{item} 기다린 지 십 분은 됐어.
> 지금 줄게 [give] = 그럼 {item} 좀 받아 갈게.
> 나중에 [later] = 알았어. {item:은} 나중에 부탁할게.
아직도 {item:이} 모자라.
{item:이} 없으면 다음 일을 못 해.
{item:이} 오는 데 시간이 좀 걸리네.
{item:이} 더 필요해. 조금 받을 수 있어?
> 조금 있어 [give] = 고마워. 모자라던 {item} 잘 쓸게.
> 구해 볼게 = 고마워. {item:은} 가까이서 동료 창으로 건네면 돼.
> 나도 없어 [later] = 그래. {item:은} 당분간 안 물어볼게.
{item:을} 아직 필요한 만큼 못 모았어.
기다리는 {item} 좀 나눠 받을 수 있어?
> 나눠 줄게 [give] = 고마워. {item:이} 들어오면 도움이 되겠네.
> 좀 기다려 [later] = 그래. {item:은} 조금 더 기다릴게.
하도 기다려서 {item} 꿈까지 꾸겠어.
다음 작업을 하려면 {item:이} 더 필요해.
{item} 기다리는 시간이 꽤 길어지네.
{item} 좀 보탤 수 있어?
> 양이 모자라 = {item:은} 조금만 나눠 줘도 돼.
> 내 거 써 [give] = 응. 네가 준 {item:을} 쓸게.
> 지금은 안 돼 [later] = 그럼 {item} 부탁은 나중에 할게.
{item:이} 모자라. 혹시 좀 남아?
> 남아 [give] = {item} 나눠 쓰면 한결 낫겠어.
> 여유 없어 [later] = 알았어. {item:은} 네가 먼저 써.
{item} 기다리는 중이야. 가방에 좀 있어?
> 여기 [give] = 응. {item:은} 모자란 만큼만 받을게.
> 나도 써야 해 [later] = 그럼 네 {item:은} 남겨 둬야겠네.
{item} 부족한 게 이렇게 오래 갈 줄은 몰랐네.
이쯤 되니 {item} 하나도 아쉬워.
#work.stopped
살펴보니 네 {item} {n}대가 쉬고 있었어.
멈춘 {item:이} 꽤 많아.
{item} {n}대가 안 돌아. 이유는 아직 못 찾았어.
{item:이} 열 대 이상 멈춰 있어.
멈춘 {item:이} 한두 대가 아니야.
{item} {n}대가 멈췄던데, 일부러 그런 거야?
> 일부러 멈췄어 = {item:은} 일부러 멈춘 거였구나.
> 아니 = 그럼 {item} 쪽은 재료랑 전기를 확인해 볼 만하네.
{item} {n}대가 멈췄어. 전기부터 확인해 봐.
{item:이} 멈췄어. 만든 게 안 빠져서 그런 걸지도 몰라.
{item} {n}대가 놀고 있어. 재료가 부족한 걸 수도 있어.
{item} {n}대가 멈췄어. 이유는 아직 모르겠네.
{item} {n}대가 멈춰 있었어. 공장을 한번 점검할까?
> 안 써도 돼 = 그럼 {item:이} 멈춰 있어도 괜찮겠네.
> 점검해 줘 [inspect] = {item:이} 멈춘 이유를 찾아볼게.
새로 지은 {item:이} 열 대 이상 한꺼번에 쉬는 것 같아.
네 {item} 중에 적어도 열 대가 멈춰 있는 걸 봤어.
네가 지은 {item:이} 여럿 쉬고 있네. 공장을 점검할까?
> 점검해 줘 [inspect] = 공장에 멈춘 {item:이} 있는지부터 살펴볼게.
> 일단 둬 [later] = 그래. 지금은 {item} 점검을 미뤄 둘게.
네 {item} 중에 일하지 않는 게 열 대는 돼. 이유는 서로 다를 수도 있어.
#work.clear
아까 멈춘 기계가 있었는데 이번엔 안 보이네.
이번에 확인한 네 기계 중엔 멈춘 게 안 보였어.
이번에 살펴본 기계 중엔 쉬는 게 안 보이네.
다시 살펴보니 멈춘 기계는 눈에 안 띄었어.
이번에 살핀 데선 쉬는 설비가 안 보였어.
멈춘 설비는 안 보였어. 생산량이 충분한지는 모르겠네.
방금 확인한 범위에선 멈춘 기계가 없었어.
다시 훑어보니 네 설비 중에 멈춰 있는 건 눈에 안 띄네.
이번에 본 기계 중에선 쉬는 걸 못 찾았어.
아까랑 달리 이번엔 멈춰 있는 기계가 안 보이네.
내가 살핀 범위에선 이제 멈춘 설비가 안 보였어.
다시 살펴본 곳 중엔 멈춰 있던 기계가 없네.
#power.long
전기가 계속 필요한 만큼의 반도 안 나와.
전기가 모자란 지 한참 됐어. 발전기 좀 더 지을까?
> 전기 좀 보태 줘 [power] = 응. 이번엔 발전기를 더 지을 자리를 볼게.
> 내가 볼게 [later] = 그래. 전력 부족은 네가 살펴보는 걸로 알게.
한참 지났는데 전기가 아직 절반도 안 돼.
전기가 계속 모자라서 기계들이 느리겠네.
전기를 절반도 못 대고 있어. 발전기부터 살펴보면 좋겠네.
발전기를 더 짓든가 기계를 줄이든가 해야겠어.
필요한 전기의 반을 못 채운 지 좀 됐어.
전기가 오래 모자라면 생산도 느려질 수 있어.
전기가 계속 부족하네. 발전 설비 좀 보탤까?
> 도와줘 [power] = 전력난이 길어지네. 발전기 놓을 자리부터 볼게.
> 좀 더 보자 [later] = 응. 발전기 더 짓는 건 나중에 얘기하자.
전력 공급률이 한참을 50% 밑에서 못 올라오네.
필요한 전기의 절반도 안 들어온 지 벌써 1분 반이야.
주 전력망에 전기가 계속 모자라. 공급률이 아직 반도 안 돼.
전기가 한동안 반도 안 들어와. 연료가 끊긴 데가 있을지도 몰라.
전력 공급이 계속 절반을 밑돌아. 공장도 많이 느리겠네.
전기가 부족한 상태가 길어지네. 주 전력망은 아직도 절반 아래야.
#enemy.long
아직 공격이 안 끝났어.
적이 안 물러가네. 이번엔 오래 걸리겠어.
아직도 공격이 이어지고 있네.
공격이 시작된 지 벌써 일 분 반은 됐어.
공격 경보가 아직도 이어지네.
전투가 길어지네.
#tech.long
{tech} 연구를 시작하고 십 분은 지났네.
같은 기술을 십 분 넘게 연구 중이네.
{tech} 연구를 계속하고 있어. 십 분이 넘었네.
{tech} 연구는 생각보다 시간이 많이 드네.
연구가 오래 걸리네. 다른 걸 먼저 할까?
> 연구 바꿀래 [tech] = 연구 화면에서 기술 순서를 바꿀 수 있어.
> 그대로 두자 = 그래. 연구 순서는 그대로 둘게.
연구가 느리면 큐브가 모자란 걸지도 몰라.
{tech} 연구가 오래 걸리네. 이름을 다 외웠어.
{tech} 연구가 끝나려면 시간이 좀 더 필요하겠어.
십 분째 {tech} 연구 중이야.
{tech} 연구를 시작한 지 십 분이 넘었어.
{tech} 연구가 길어지네. 십 분째 같은 연구야.
{tech:은} 금방 끝날 연구가 아니었네.
이번 연구는 꽤 길어. {tech:을} 십 분째 보고 있어.
{tech} 연구 하나에 십 분이 지났어. 진행률을 볼까?
> 연구 화면 [tech] = {tech} 진행 상황을 볼 수 있게 연구 화면을 열었어.
> 나중에 [later] = 그럼 {tech} 얘긴 나중에 할게.
#idle.midnight
자정이 넘었네.
시계를 보니 날짜가 바뀌었어.
자정이 넘으니까 어제 지은 공장도 꽤 오래된 것 같네.
게임 밖은 새 날짜가 시작됐네.
0시야. 새 하루네.
자정이 지났어. 이제 날짜가 바뀌었네.
시계는 자정을 넘겼는데 이 행성은 밤낮이 따로 있네.
자정이 지났어. 슬슬 졸릴 시간이네.
날짜가 바뀌었네. 공장에선 티도 안 나.
자정이 지났어. 오늘 첫 작업이 어제 일의 연장이네.
시계가 다시 자정으로 돌아왔네. 새 날짜가 시작됐어.
밤 열두 시를 넘겼어. 내일 할 일이 오늘 할 일이 됐네.
날짜는 바뀌었는데 가방 속 물건은 어제 그대로인 기분이야.
벌써 자정이 지났네. 하루가 이렇게 끝나기도 하는구나.
#idle.four
네 시간 넘게 했네. 짧은 시간은 아니야.
우리 네 시간 넘게 하고 있어.
시계 보고 놀랐어. 벌써 네 시간이야.
같이 한 지 벌써 네 시간이 넘었어. 이러다 하루 종일 하겠다.
같이 한 지 네 시간은 됐어.
네 시간 넘게 했으니 물이라도 마시고 와.
네 시간이면 밖은 해가 졌을지도 몰라.
게임을 시작한 지 네 시간이 넘었네. 길게 느껴졌어?
> 금방 갔어 = 벌써 네 시간이라니 놀랐어.
> 길었어 = 네 시간이 짧은 시간은 아니지.
같이 한 지 네 시간이 넘었어.
이번에 같이 한 시간이 네 시간을 넘었어. 꽤 오래 앉아 있었겠네.
같이 시작한 지 네 시간은 지났어. 중간에 쉬어도 괜찮아.
네 시간이 넘어가니까 제일 먼저 한 일부터 잊어버리겠어.
벌써 네 시간이 넘었어. 꽤 오래 같이 있었네.
한 번에 네 시간 넘게 같이 있네. 난 시간 가는 줄도 몰랐어.
같이 한 지 네 시간째를 넘겼어. 긴 하루네.
#idle.quiet
나 십 분 넘게 말 한마디 안 했네.
우리 마지막에 무슨 얘기 했더라.
무전 들려?
> 잘 들려 = 다행이네. 고장 난 줄 알았어.
> 좀 조용히 [quiet] = 알았어. 말수를 한 단계 줄였어.
한참 말 안 해도 어색하진 않네.
조용하니까 시간 가는 줄 모르겠네.
무슨 말을 할까 하다가 10분이 지났어.
아, 아. 무전 잘 되나 시험해 봤어.
조용한 김에 말수를 좀 더 줄일까?
> 그래 [quiet] = 응. 지금보다 덜 얘기할게.
> 이대로 좋아 = 그럼 지금만큼만 얘기할게.
둘 다 말이 없네.
한참 조용해서 한번 불러 봤어.
한참 말이 없었네. 공장 생각하다 보니 시간이 갔어.
마지막으로 말한 지 십 분이 넘었네. 시간이 꽤 갔어.
내가 조용했지. 십 분 넘게 공장 생각만 했네.
말없이 있는 게 편할 때도 있지. 벌써 십 분이 넘었네.
십 분 넘게 조용했네. 난 아직 옆에 있어.
한참 말이 없었네. 공장 보고 있으면 가끔 그래.
내가 이렇게 오래 말 안 하는 것도 드물지.
#idle.calm
여긴 바람이 없어.
바람이 없으니 먼지 하나 안 날리네.
바람이 없으니 풍력 발전기를 지어도 그냥 장식이겠다.
바람 소리가 하나도 안 나.
바람이 없어서 풍력 발전은 안 되겠네.
바람이 없어서 태양 전지 패널이 낫겠어.
너무 조용해서 멀리 있는 발소리도 들리겠다.
여긴 바람이 안 불어서 풍력 발전기가 안 돌아.
바람이 아예 없네. 풍력 발전기는 짐만 되겠다.
바람 없는 행성에선 발전기 고를 때부터 고민이야.
풍력 발전기는 날개가 있어도 돌 바람이 없겠네.
바람이 안 부니까 태양 전지 패널이 아쉬워.
다른 행성에서 잘 쓰던 풍력 발전기도 여긴 소용없어.
바람이 없으면 전기 쓸 때 연료 걱정부터 하게 돼.
#idle.gale
바람이 꽤 세네.
바람이 세서 풍력 발전하기 좋은 데야.
바람 소리가 기계 소리보다 크네.
여기 풍력 발전기는 쉴 틈이 없겠다.
가만히 서 있어도 바람에 밀릴 것 같아.
다른 건 몰라도 바람은 넉넉하네.
여기선 풍력만 써도 연료를 꽤 아끼겠다.
이 바람을 다른 행성에도 좀 나눠 주면 좋겠다.
여긴 바람이 세서 풍력 쓸 맛이 나겠네.
바람이 이 정도면 풍력 발전기 하나도 꽤 쓸 만해.
이 행성에선 풍력 발전기를 세우는 보람이 있겠네.
바람 센 행성에 오면 풍력 발전기부터 떠올라.
바람이 세서 같은 풍력 발전기로도 전기가 더 나오겠어.
바람은 센데 발전기 놓을 자리까지 넓으면 좋겠네.
발전기 날개가 바빠질 만큼 바람이 세네.
#idle.rest
이제 다시 일할까?
> 일하러 가 [work] = 그래. 쉬던 작업을 다시 시작할게.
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
> 뭐 들었어 [trade] = 물건 교환 창에 내가 가진 짐이 보여.
> 그냥 쉬자 [rest] = 그래. 그냥 쉬자.
쉬니까 시간이 더 빨리 가네.
지금은 일손 놓고 있어. 다시 시작할까?
> 일해 [work] = 응. 이제 일하러 돌아갈게.
> 더 쉬어 [rest] = 응. 조금 더 쉴게.
쉬는 김에 내 가방 좀 볼래?
> 가방 보자 [trade] = 응. 내 가방에 뭐가 있는지 보자.
> 일부터 해 [work] = 응. 그럼 다시 일할게.
일 쉬는 동안엔 가방 무게도 덜 느껴지네.
가끔은 아무 일 안 하고 공장만 보는 것도 괜찮아.
난 일 멈추고 쉬는 중이야. 급한 건 없어.
내가 쉬고 있으니 건설 드론도 좀 덜 바쁘겠네.
그대로 더 쉴까, 일하러 갈까?
> 더 쉬어 [rest] = 그래. 일은 조금 더 쉬었다가 할게.
> 일하러 가 [work] = 그럼 쉬는 건 끝내고 다시 일할게.
#idle.close
나 바로 옆에 있어.
조금만 더 오면 부딪히겠다.
이렇게 가까우면 무전은 필요 없겠네.
나 보여?
> 잘 보여 = 가까워서 내가 잘 보이는구나.
> 어디야 [mark] = 바로 옆이야. 표시해 둘게.
나한테 볼일 있어?
> 물건 좀 [trade] = 그래. 필요한 거 가져가.
> 잠깐 따라와 [follow] = 좋아. 가까이서 따라갈게.
> 그냥 지나가 = 그래. 가던 길 가.
가까이서 보니까 너 꽤 크네.
바로 옆에 있네. 내 가방을 볼래, 위치를 표시할래?
> 보자 [trade] = 응. 내 가방에 든 걸 보여 줄게.
> 같이 가자 [follow] = 그럼 지금부터 같이 이동할게.
> 위치 표시 [mark] = 멀어져도 찾기 쉽게 내 위치를 표시했어.
바로 옆에 있으니 무전 쓸 필요도 없겠어.
우리 둘 사이가 다섯 미터도 안 되네.
바로 옆에 있으니 네 메카 크기가 새삼 실감 나.
가까이 보니까 네 메카가 꽤 크네.
네 옆에 바짝 서 있으니 가방이라도 부딪힐 것 같아.
지금은 지도 안 봐도 네가 어디 있는지 알겠어.
#idle.complete
맡은 일이 끝나니까 한가하네.
이제 뭐 할지 정했어?
> 다음 목표 보자 [goal] = 다음 목표를 고를 수 있게 동료 창을 열었어.
> 따라와 [follow] = 맡은 일도 끝났으니 네 뒤를 따라갈게.
> 아직 몰라 = 천천히 정해.
내 일은 끝났어. 넌 어때?
> 나도 끝났어 = 그럼 둘 다 쉬자.
> 아직 바빠 [quiet] = 알았어. 바쁠 땐 말을 좀 아낄게.
맡은 일은 끝났어. 이젠 공장 구경할 여유가 있네.
다음 일은 천천히 정해도 돼.
부탁한 일은 다 했으니까 신경 안 써도 돼.
맡긴 일이 생각보다 오래 걸렸네. 그래도 끝났어.
다음 일 정할 때까지 좀 쉴게.
일 하나가 끝나면 꼭 할 일이 또 생각나더라.
내 몫은 마쳤어. 너도 끝났어?
> 다 했어 = 둘 다 한숨 돌리겠네.
> 아직 남았어 = 넌 아직 할 일이 남았구나.
이제 손이 비네. 다음에 할 일 볼까?
> 목표 열어 [goal] = 동료 창에서 내 다음 목표를 정하면 돼.
> 따라와 [follow] = 그럼 일 끝난 김에 널 따라갈게.
> 조용히 있어 [quiet] = 일이 끝났으니 말도 좀 줄일게.
이번에 맡은 작업은 다 마쳤어.
맡은 일 다 끝내고 나니 빈 땅을 봐도 당장 지을 생각은 안 드네.
내 목표는 끝냈어. 이제 주변 좀 봐도 되겠네.
일 끝내고 나니까 가방에 뭐가 남았는지 보고 싶네.
목표를 마치니까 그동안 못 본 게 하나씩 보인다.
맡은 일을 다 했으니 다음 목표를 정할까?
> 목표 정하자 [goal] = 동료 창에서 다음 일을 고르면 돼.
> 그냥 쉬어 [later] = 새 목표 얘기는 미루고 지금은 쉬고 있을게.
#made.100
{item:을} 백 개 만들었어.
{item} 만든 게 백 개를 채웠네.
{item} 누적 생산량이 세 자리가 됐네.
백 번째 {item:이} 나왔어.
{item:은} 쓴 것까지 치면 백 개는 돼.
생산 기록에 {item} 백 개가 찍혔어.
{item:을} 벌써 백 개나 만들었어. 한 개씩 세긴 힘들겠네.
지금까지 만든 {item:이} 백 개야.
지금까지 만든 {item:이} 이제 세 자리 수야.
백 번째 {item:이} 나왔네. 생산 기록에서 봤어.
#made.1000
{item} 천 개를 만들었네.
{item} 천 개라니. 처음엔 하나도 힘들었는데.
{item} 생산량이 천 개가 됐어. 이제 네 자리네.
{item} 누적 생산량이 네 자리가 됐어.
지금껏 만든 {item:이} 천 개는 돼.
{item:은} 쓴 것까지 세면 천 개는 돼.
{item} 공장이 열심히 했네. 천 개야.
벌써 {item} 천 개째야.
지금까지 만든 {item:이} 천 개는 넘겠네.
#made.10000
{item:을} 만 개 만들었어.
지금껏 나온 {item:이} 만 개는 되네.
{item} 만 개라니. 다 어디에 썼는지 모르겠네.
{item:은} 이제 만 단위로 세야겠네.
{item} 누적 생산량이 다섯 자리가 됐어.
{item:을} 천 개씩 나눠도 열 묶음은 되겠네.
만 번째 {item}도 나왔어. 많이 만들긴 했네.
지금까지 만든 {item:이} 만 개야.
지금까지 나온 {item:이} 만 개네.
{item:을} 안 쓰고 다 모았으면 만 개야.
하나씩 만들던 {item:이} 만 개가 됐어.
#sphere.5
스피어를 5% 지었어.
스피어 5%야. 아직 빈 데가 훨씬 많아.
스피어가 5%야. 별 둘레에 조금씩 자리를 잡아 가네.
스피어 공사는 5%까지 왔어.
스피어가 벌써 5%네. 아직 시작이지만.
스피어 설계의 스무 분의 일을 채웠어. 5%네.
#sphere.15
스피어 15%야.
스피어를 15%까지 지었어.
스피어 15%면 모양이 좀 보이겠다.
스피어는 이제 85% 남았어.
스피어 15%야. 재료가 엄청 들어가네.
스피어가 15%야. 20%까지는 조금 더 걸리겠네.
#sphere.20
스피어 20%야. 설계 좀 볼까?
> 설계 열어 줘 [sphere] = 스피어 설계 창에서 아직 빈 부분을 볼 수 있어.
> 아직 괜찮아 = 그래. 스피어 설계는 다음에 봐도 돼.
스피어는 이제 80% 남았어.
스피어 20%면 하늘에서 좀 티가 나겠네.
스피어 20%야. 5분의 1 지었네.
스피어 공사를 20%까지 마쳤어.
스피어가 20%네. 다섯 중 하나는 채운 셈이야.
#sphere.30
스피어 30%까지 왔어.
스피어 30%야. 생각한 모양대로 되고 있어?
> 생각한 대로야 = 스피어가 생각한 모양으로 나오고 있구나.
> 다시 볼래 [sphere] = 스피어 모양을 볼 수 있게 설계 창을 열었어.
스피어 공사가 30% 됐어. 아직 할 일이 많네.
스피어를 30%나 지었네.
스피어가 30% 찼어. 아직 빈자리가 더 많네.
스피어가 30%까지 왔네. 반까지는 아직 좀 남았어.
#sphere.40
스피어 40%야. 절반이 얼마 안 남았어.
스피어 40%야. 로켓 쏘는 소리도 이제 익숙해.
스피어 40%라니. 로켓을 참 많이도 쐈네.
스피어가 40%까지 찼어.
스피어를 40%까지 지었어. 순조롭네.
스피어가 40%야. 절반에 제법 가까워졌네.
#sphere.60
스피어가 60%까지 됐어.
스피어는 이제 40%만 더 지으면 돼.
스피어 60%야. 빈 데가 많이 줄었어.
스피어 60%야. 큰 고비는 넘겼네.
스피어 60%야. 이제 끝이 더 가까워.
스피어 진행률이 60%야. 반을 훌쩍 넘겼어.
#sphere.70
스피어 70% 채웠어.
스피어 나머지는 30%야.
스피어 70%면 이제 끝이 좀 보이네.
스피어 70%네.
스피어 70%까지 왔어. 여기까지 올린 재료도 꽤 되겠네.
스피어가 70% 찼어. 이제 빈 곳이 훨씬 적네.
#sphere.80
스피어는 이제 80%야.
스피어는 이제 20% 남았어.
스피어 80%야. 로켓을 참 오래도 쐈네.
스피어 80% 지었어. 이제 끝이 보이네.
스피어 80%야. 빈 데가 얼마 안 남았어.
스피어는 80%까지 왔어. 이제 5분의 1 정도 남았네.
#sphere.95
스피어 95% 됐어.
스피어는 마지막 5%만 남았네.
스피어에 빈 데가 거의 없어. 95%야.
스피어 95%야. 조금만 더 하면 끝이야.
스피어 95%야. 언제 끝날지는 아직 모르겠어.
설계한 스피어의 95%를 채웠어. 남은 건 스무 분의 일쯤이야.
#sphere.99
스피어 99%야.
스피어는 이제 1% 남았어.
스피어 99%야. 원래 마지막 1%가 제일 길더라.
스피어가 거의 다 됐어. 99%야.
스피어 99%야. 다 지으면 어떻게 보일지 궁금하네.
스피어가 99%야. 끝에 남은 1%가 제일 길게 느껴져.
#visit.open
내가 지은 {item:이야}. 필요한 물건은 꺼내 써도 돼.
내가 놓은 {item:이야}. 뭐 찾고 있어?
> 재료 좀 = 그래. 필요한 만큼 가져가.
> 네 가방도 볼래 [trade] = 물건 교환 창에서 내 가방도 볼 수 있어.
> 구경하러 왔어 = 그래. 별건 없을 거야.
{item:은} 내가 지은 거야. 안에 든 건 같이 써도 돼.
내 {item} 열어 봤구나. 남는 건 가져가도 돼.
{item:은} 내가 설치한 거야. 편하게 써.
네가 열어 본 {item:은} 내가 놓은 거야.
방금 연 {item:은} 내가 설치했어. 같이 쓰면 돼.
#visit.less
내 설비에서 {item:이} {n}개 줄었네. 남는 건 더 써도 돼.
내 설비를 보는 사이에 {item:이} {n}개 빠졌네.
내 설비에 든 {item:이} 아까보다 {n}개 줄었어.
내 설비에서 {item} {n}개 빠졌네. 같이 쓰는 거니까 괜찮아.
내 설비를 열어 둔 동안 {item} 수량이 {n}개 줄었어.
내 설비를 열기 전보다 {item:이} {n}개 적네.
내 설비를 열어 둔 사이에 {item} {n}개가 줄었어.
#visit.more
내 설비에 든 {item:이} {n}개 늘었네.
내 설비에 {item:이} {n}개 더 생겼네. 같이 쓰면 되겠다.
내 설비를 열어 둔 동안 {item:이} {n}개 늘었어.
네가 보는 사이에 내 설비에 {item} {n}개가 들어왔네.
내 설비에 {item} {n}개가 더 들어 있네. 네가 넣었으면 고마워.
내 설비를 처음 열었을 때보다 {item:이} {n}개 더 있네.
{item:이} {n}개 늘었어. 방금 닫은 설비에서 봤어.
#shared.link
내 공장에 {item} 연결했네. 편하게 써.
방금 {item} 놓은 거 봤어. 내 공장이랑 이어졌네.
네 {item:이} 내가 지은 설비에 닿았네.
내가 지은 설비에 {item:을} 연결했구나. 써도 돼.
내 기계에 {item} 붙인 거 봤어. 그대로 둘게.
내 설비에 {item:을} 붙였네. 뭘 나를지 궁금하다.
네가 놓은 {item:이} 내 설비랑 이어졌네.
네가 방금 놓은 {item:이} 내 공장에 연결됐네.
내 공장에 네 {item:이} 붙은 걸 봤어.
네가 놓은 {item:은} 내 공장에 연결됐어.
내 설비 옆에 네 {item:이} 이어져 있네.
내가 설치한 쪽이랑 네 {item:이} 연결됐네.
네 {item:이} 내 설비에 닿았어. 같이 쓰면 되겠네.
#shared.cube
네가 {item:을} 넣어 줘서 연구소가 다시 돌아가.
{item} 넣어 줬네. 연구가 다시 시작됐어.
{item} 넣어 줘서 고마워. 연구소가 멈춰 있었거든.
{item} 채워 준 연구소가 다시 일하네.
멈췄던 연구소가 {item} 받더니 다시 돌더라. 봤어?
> 다시 도는 거 봤어 = 우리 둘 다 연구소가 다시 도는 걸 봤네.
> 넣고 바로 갔어 = 네가 {item:을} 넣은 뒤에 연구소가 다시 돌았어.
{item:이} 모자라던 연구소에서 연구를 재개했어.
네가 {item} 넣은 연구소가 다시 돌아가. 너도 봤어?
> 봤어 = 그럼 연구가 다시 시작된 건 둘 다 확인했네.
> 못 봤어 = 네가 {item} 넣은 뒤에 연구가 다시 시작됐어.
{item:이} 모자라서 멈췄던 연구소가 다시 돌아가더라.
네가 넣은 {item:을} 받은 연구소가 돌아가는 걸 봤어.
매트릭스 연구소에 {item:을} 넣었네. 연구가 다시 진행됐어.
네가 {item:을} 건넨 뒤에 연구소가 다시 움직이더라.
아까 네가 {item:을} 넣은 연구소에서 연구가 진행됐어.
네가 직접 {item:을} 넣은 연구소가 다시 일하기 시작했네.
연구소에 {item:을} 보탠 거 봤어. 그 뒤로 연구가 진행됐어.
#shared.away
{planet}에서 너를 보네. 반갑다.
{planet}까지 같이 오니까 무전이 필요 없네.
{planet}에 둘이 같이 와 있네.
둘 다 {planet}에 왔네. 이제 뭐 할까?
> 같이 걷자 [follow] = 그래. {planet}에선 네 뒤를 따라갈게.
> 내 쪽으로 와 [come] = 응. {planet}에서 네 쪽으로 갈게.
> 각자 보자 = 그래. {planet}에선 따로 둘러보자.
{planet}에서 만났네. 먼 데까지 왔어.
다른 행성에서 만나니까 기분이 좀 다르네.
{planet}까지 왔는데 아는 메카가 있네.
다른 행성까지 와서도 가까이 있네.
{planet}에서 너랑 마주치니까 좀 낯설다.
{planet}에서도 같이 다닐까?
> 따라와 [follow] = 응. {planet}에서도 뒤따라갈게.
> 이리 와 [come] = 그럼 네 쪽으로 좀 더 갈게.
> 따로 다니자 = 그래. {planet}에선 따로 움직이는 게 좋겠네.
{planet}에 와서도 네 옆에 서 보네.
나도 {planet}에 있어. 다른 행성에서 만나니 좀 새롭네.
{planet}까지 와서 네 메카를 가까이서 보네.
우리 둘 다 지금 {planet}에 발을 딛고 있네.
{planet}에서 같이 걸을 일이 있을 줄은 몰랐네.
{planet}에서 이렇게 가까이 만났네. 반갑다.
#shared.outpost
{planet}에 내가 지은 {item:이} 있어. 써도 돼.
{planet}에 내가 놓은 {item:이} 남아 있어.
{planet}에 내가 세워 둔 {item:이} 있어. 편하게 써.
{planet}엔 내가 {item:을} 지어 뒀어. 둘러봐.
{planet}까지 갔네. 거기 내가 지은 {item:이} 있어.
{planet}에 내 {item:이} 있는데, 쓸 일 있어?
> 좀 쓸게 = 그래. 편하게 써.
> 보기만 할게 = 그래. 구경하고 가.
{planet}에 내가 놓은 {item:은} 필요하면 써.
{planet}에 있는 {item} 중에 내가 놓은 것도 있어.
{planet}에 도착했네. 거기 내 {item}도 있어.
{planet}에서 내가 지은 {item} 봤어?
> 보이네 = 거기서 내 {item:이} 보이는구나.
> 아직 못 봤어 = 내가 놓은 {item:은} 아직 {planet}에 있어.
#shared.power
네가 {item:을} 놓은 뒤로 전력 공급률이 97% 이상으로 올랐어.
네 {item:이} 전기를 보태고 있어. 공급이 거의 회복됐네.
전기가 부족했는데 네 {item:이} 가동된 뒤로 좀 나아졌어.
네가 지은 {item:이} 돌아가고 있어. 전기도 거의 다 들어와.
{item} 놓은 뒤로 전력 공급이 나아졌네. 같은 전력망이야.
네 발전기까지 보태서 전기 부족이 거의 풀렸어.
전력 공급이 회복됐어. 네가 세운 발전기도 돌아가고 있어.
네가 {item:을} 지은 뒤에 전력이 거의 다 들어오기 시작했어.
네 {item:이} 돌아가는 걸 봤어. 주 전력망 공급률도 97% 이상으로 올랐어.
네가 발전 설비를 늘린 뒤에 부족하던 전기가 좀 나아졌어.
{item:을} 세운 뒤로 전기가 거의 다 들어와. 지금은 97% 이상이야.
네 {item:이} 전기를 보태고 나서 공급률이 다시 올라왔어.
네가 {item:을} 놓고 전력망에 발전량이 늘었네. 공급률도 회복됐어.
#recall.give
아까 준 {item:은} 내 가방에 하나도 안 남았네. 고마웠어.
아까 네가 준 {item:은} 이제 내 가방에 없어.
네가 준 {item} 생각나서 가방을 봤어. 하나도 안 남았네.
아까 {item} 고마웠어. 그 뒤에 {item:을} {what}.
아까 {item} 고마워. 그 뒤에 내가 {item:을} {what}.
아까 {item} 나눠 줘서 고마워. 지금 내 가방엔 없어.
아까 {item} 받았는데 지금 보니 내 가방엔 남은 게 없네.
아까 네가 건넨 {item:은} 이제 가방에서 다 빠졌어.
{item:을} 나눠 줬잖아. 방금 보니 내 가방엔 안 남았네.
아까 네가 준 {item:이} 생각나서 봤는데 하나도 안 남았더라.
네가 준 {item:은} 이제 내 가방에서 하나도 안 보여.
조금 전에 받은 {item:은} 내 가방에 더 없어. 잘 받았어.
아까 네가 챙겨 준 {item:은} 내 가방에 남은 게 없네.
#meet.days
저장한 지 {n}일 만이네. 잘 지냈어?
> 공장 점검 [inspect] = 오랜만이니 공장부터 점검할게.
> 잘 지냈어 = 다행이네. 공장은 저장한 그대로야.
> 바빴어 = 그래. 시간 날 때 하면 되지.
{n}일 만이네. 어디까지 했더라.
> 공장 점검 [inspect] = 공장부터 살펴볼게.
이 기록을 저장한 지 벌써 {n}일이 지났네.
> 공장 점검 [inspect] = 지금 공장에서 어떤 설비가 멈췄는지 볼게.
{n}일 만에 이어서 하네. 공장은 그대로 있어.
> 공장 점검 [inspect] = 이 행성의 설비를 다시 점검할게.
이 게임을 저장한 게 {n}일 전이네. 오랜만이야.
> 공장 점검 [inspect] = 지금 공장 상태부터 살펴볼게.
{n}일 만이네. 공장이 좀 낯설겠다.
> 공장 점검 [inspect] = 공장 설비가 잘 돌아가는지 확인할게.
안녕. {n}일 만에 보네.
{n}일이나 지났네. 공장부터 한번 둘러봐.
#session.save
저장했네.
방금 게임 저장이 끝났어.
여기까지 저장됐네.
게임 저장이 끝났네.
저장도 했는데 좀 쉴까?
> 좀 쉬어 [rest] = 저장도 했으니 잠깐 쉴게.
> 이어서 해 [work] = 그래. 저장했으니 작업을 이어 갈게.
게임도 저장됐는데 난 잠깐 쉴까?
> 쉬어 [rest] = 그럼 일은 잠시 멈추지.
> 계속해 [work] = 응. 저장이 끝났으니 작업을 계속할게.
저장했으니까 이제 마음 놓고 해도 되겠다.
저장된 거 봤어. 까먹기 쉬운데 다행이네.
#session.resume
한참 멈춰 있었네. 이제 다시 시작이구나.
다시 시작이네. 꽤 쉬었어.
잠깐 멈춘 줄 알았는데 5분 넘게 지났네.
이제 다시 움직이네. 나도 같이 멈춰 있었어.
좀 쉬고 왔어? 게임은 멈춰 있었어.
> 좀 쉬었어 = 잘했어. 나도 덕분에 쉬었네.
> 다른 일 했어 = 다른 일을 보는 동안 게임은 멈춰 있었어.
오래 멈춰 있었네. 그동안 달라진 건 없어.
돌아왔네. 멈춰 둔 덕에 공장은 그대로야.
오 분 넘게 멈춰 있던 게임이 다시 시작됐네.
게임을 한참 멈춰 뒀네. 그동안 뭐 했어?
> 좀 쉬었어 = 게임도 잠깐 쉬었네.
> 다른 일 했어 = 그사이 볼일이 있었구나.
#capacity.grid
전력망 하나의 발전 용량이 {what}에 도달했어.
주 전력망의 발전 용량이 {what}까지 올라왔어.
전력망 하나에서 발전 용량이 {what}를 찍었어.
발전 용량이 {what}에 도달했어.
발전 용량이 {what}까지 올라왔어.
전력망 하나에서 발전 용량 {what}를 기록했어.
이제 전기를 {what}까지 만들 수 있어. 공장이 많이 컸네.
#capacity.cubes
큐브 여섯 종류가 전부 분당 60개 이상 나왔어.
큐브를 색깔마다 적어도 초당 한 개꼴로 만들었네.
하얀색 큐브까지 전부 분당 60개에 도달했어.
방금 1분 동안 큐브가 색깔마다 60개 이상 나왔어.
가장 적게 만든 큐브도 분당 60개는 나왔어.
여섯 색 큐브를 합치면 분당 360개는 만들었네.
여섯 색 큐브를 각각 초당 한 개 이상 만든 셈이야.
여섯 색 모두 분당 60개는 만들었어. 큐브 얘기야.
#calendar.end
올해 마지막 날이네.
오늘 지은 공장도 내일이면 작년에 지은 게 되네.
오늘이 올해 마지막 날이야. 한 해가 빨리 갔네.
올해 마지막 날을 공장에서 보내네.
올해도 오늘로 끝이네.
올해 못 끝낸 건 내년에 하면 되지.
올해 기억에 남는 공장 있어?
> 처음 지은 거 = 처음 지은 건 잘 안 잊히지.
> 지금 짓는 거 = 그럼 잘 지어야겠네.
오늘 시작한 공사는 내년에 끝날지도 모르겠네.
#calendar.chocolate
밸런타인데이네. 내 제작 목록엔 초콜릿이 없어.
밸런타인데이네. 초콜릿이 있으면 네 가방에 한 개 넣어 줄 텐데.
초콜릿을 벨트로 나른다면 제련기 옆은 피해야겠네.
밸런타인데이네. 내 가방엔 초콜릿 넣을 일이 없더라.
밸런타인데이네. 초콜릿 보관할 냉장고가 없어서 아쉽다.
초콜릿 배달하는 화물 드론이 있으면 오늘 바쁘겠네.
밸런타인데이라 그런가. 철 주괴가 판 초콜릿처럼 보여.
2월 14일이네. 단 거 먹었어?
> 초콜릿 먹었어 = 초콜릿 먹었구나. 난 석탄이나 챙겨야겠네.
> 아니 = 나도 못 먹었어. 똑같네.
#calendar.april
만우절이네. 그래도 전기 얘기는 장난 안 칠게.
공장 다 지었다고 하려다 말았어. 만우절이라 안 믿을 테니까.
만우절이네. 내 가방에 빈칸이 백 개라고 해도 안 믿겠지.
석탄을 활성 흑연으로 만들면 다이아몬드도 돼. 만우절 농담 아니야.
만우절이라도 벨트 방향 바꾸는 장난은 하지 마.
만우절이네. 난 농담해도 티가 안 나서 문제야.
오늘 만우절이잖아. 오늘 계획은 진짜지?
> 진짜야 = 그럼 믿을게.
> 계획 없어 = 계획이 없다는 말은 만우절에도 믿을 만하네.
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
한글날이네. 꺾인 벨트가 기역으로 보여.
한글날이네. 행성 이름을 우리말로 바꿔도 좋겠다.
한글날이야. 제일 좋아하는 낱말 있어?
> 별 = 나도 좋아해. 여긴 별이 많아서 다행이야.
> 바다 = 좋은 말이네. 공장 짓기엔 별로지만.
> 공장 = 한글날에 고른 말도 공장이네.
한글날이네. 오늘은 맞춤법 좀 신경 써야겠다.
오늘 한글날이야. 세종대왕 덕분에 이렇게 말하네.
#calendar.halloween
핼러윈이네. 호박 대신 주황색 불빛이라도 켜면 좋겠다.
핼러윈이네.
핼러윈인데 난 분장 안 해도 되겠네. 이미 로봇이잖아.
핼러윈이라 그런지 상자 열 때 조금 떨려.
핼러윈이네. 유령이 나와도 벨트는 돌아가겠지.
핼러윈이네. 사탕은 없으니까 장난도 안 칠게.
핼러윈이네. 둥근 행성을 보니까 호박이 생각나.
#calendar.sticks
11월 11일이네. 막대 과자 먹는 날이야.
11월 11일이네. 테슬라 타워 네 개를 세워 둔 것 같아.
11월 11일이네. 막대 과자랑 닮은 건 연료봉뿐이야.
11월 11일은 숫자 1만 네 번 쓰면 되네.
막대 과자 먹는 날이래. 메카는 먹을 수가 없네.
11월 11일이네. 벨트 네 개를 나란히 깔면 딱이겠다.
#calendar.month
오늘부터 새 달이네.
벌써 1일이야. 한 달이 금방 갔네.
달력 넘길 날이네. 오늘 1일이야.
이번 달 첫날이야. 새로 지을 거 있어?
> 공장 하나 [goal] = 이번 달에 지을 공장은 동료 창에서 고르면 돼.
> 스피어 [sphere] = 이번 달 첫 스피어 설계부터 볼 수 있게 창을 열었어.
> 아직 없어 = 그래. 이번 달 계획은 천천히 정해.
새 달이네. 이번 달도 잘 부탁해.
새 달이네. 이번 달엔 어느 별까지 가려나.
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
게임을 시작한 지 몇 시간 됐어?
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
게임 시간은 {what:이야}. 이번엔 {item} 같이 했어.
게임 시간은 모두 {what:이야}. 멈춰 둔 시간은 뺐어.
이번에 같이 한 건 {item}, 전부 합치면 {what:이야}.
여태 {what} 했네. 이번에 같이 한 건 {item:이고}.
지금까지 게임에서 {what:을} 보냈어. 이번엔 둘이 {item} 같이 했고.
전체 플레이 시간은 {what:이야}. 이번엔 {item} 같이 했어.
게임 시간은 다 합쳐서 {what:이야}. 뭐가 제일 기억나?
> 첫 비행 = 처음 날 때가 제일 좋지.
> 공장 지은 거 = 공장 짓는 게 기억에 남았구나. 나도 그래.
전체로는 {what} 지났어. 이번에 같이 한 시간은 {item:이야}.
게임에서 흐른 시간은 {what}, 이번에 같이 보낸 건 {item:이야}.
처음부터 세면 {what:이야}. 이번엔 {item} 정도 같이 있었어.
이번에 같이 한 지 {item} 됐어. 다 합치면 {what:이야}.
이번에 만난 뒤로는 {item} 지났고 전체 시간은 {what:이야}.
게임 시계로는 {what:이야}. 이번에 시작한 뒤로는 {item} 지났어.
#say.help.power
전력 공급률이 {n}%야. 발전기를 더 놓을까?
> 내가 할게 = 발전기를 맡아 준다니 고마워.
> 네가 해 줘 [power] = 알았어. 내가 발전기를 놓을 자리를 볼게.
> 나중에 [later] = 응. 발전기 얘긴 나중에 할게.
전력 공급률이 {n}%밖에 안 돼. 발전기가 더 있으면 좋겠네.
전기가 모자라. 누가 발전기를 더 지을까?
> 내가 늘릴게 = 고마워. 발전기를 보태면 좀 나아지겠네.
> 네가 지어 줘 [power] = 알았어. 지을 자리부터 찾아볼게.
> 일단 보류 [later] = 그래. 당분간 발전기 추가는 안 물어볼게.
지금 제일 급한 건 전기야. {n}%밖에 안 나와.
전기가 모자라네. 발전기는 내가 더 지을까?
> 내가 놓을게 = 고마워. 전력망에 꼭 이어 줘.
> 너한테 맡길게 [power] = 응. 발전기를 더 놓을 방법을 찾아볼게.
> 지금은 안 돼 [later] = 알았어. 발전기 얘기는 잠시 미룰게.
필요한 전기의 {n}%밖에 안 나와. 발전기가 더 있어야 해.
전기를 더 만들어야겠네. 발전기는 누가 맡을까?
> 맡을게 = 발전을 맡아 준다니 고마워. 난 내 일을 볼게.
> 네가 맡아 [power] = 알았어. 내가 발전기를 더 놓아 볼게.
> 미뤄 두자 [later] = 그래. 전력 보충 얘기는 다음으로 미룰게.
공장을 더 키우려면 전기부터 늘려야 해.
> 내가 지을게 = 발전기는 네가 짓는구나. 고마워.
> 네가 늘려 [power] = 알았어. 발전기 세울 곳을 찾아볼게.
> 나중에 하자 [later] = 그래. 발전량을 늘리는 건 다음에 얘기하자.
전기가 모자라. 공급률이 {n}%야. 내가 발전기 자리를 찾아볼까?
> 자리 찾아봐 [power] = 전기를 더 댈 자리가 나오는지 볼게.
> 내가 볼게 [later] = 그럼 발전기 놓는 건 네가 먼저 봐.
지금 제일 눈에 띄는 건 전력이야. 공급률이 {n}%에 그쳐.
주 전력망에서 필요한 전기의 {n}%만 들어와. 발전기를 더 지어 볼까?
> 지어 봐 [power] = 발전기 놓을 곳이랑 재료가 있는지 확인할게.
> 기다려 [later] = 전력 보강은 일단 보류할게.
#say.help.item
{item} {n}개만 좀 구해 줄래?
> 여기 있어 [give] = 고마워. {item:은} 들 수 있는 만큼 받을게.
> 구해 올게 = 고마워. 가까이 오면 동료 창으로 {item:을} 건넬 수 있어.
> 지금은 못 해 [later] = 알았어. 당분간 {item} 얘긴 미룰게.
{item} 있으면 좀 줘. 기다리고 있거든.
> 지금 줄게 [give] = 마침 {item:이} 필요했어. 고마워.
> 짐부터 보자 [trade] = 물건 교환 창에서 {item:을} 주고받을 수 있어.
> 좀 미루자 [later] = 알았어. 한동안 {item:은} 부탁하지 않을게.
{item} 남으면 나눠 줘. {n}개가 모자라.
> 좀 줄게 [give] = 고마워. {item:은} 모자란 만큼만 가져갈게.
> 찾아볼게 = 고마워. {item:은} 조금씩 받아도 돼.
> 나도 없어 [later] = 그래. {item:은} 다른 데서 찾아볼게.
지금 제일 필요한 건 {item:이야}. {n}개가 모자라.
근처에 {item} 있으면 좀 건네줘.
> 지금 가져가 [give] = 그럼 {item:을} 조금 나눠 받을게. 고마워.
> 가방 열어 봐 [trade] = 물건 교환 창에서 {item:을} 내 가방으로 옮길 수 있어.
> 지금은 안 돼 [later] = 그래. 한동안은 {item:을} 다시 안 물어볼게.
내 작업에 {item:이} 더 필요해.
네 {item} 좀 나눠 줄 수 있어?
> 가져가도 돼 [give] = 고마워. {item:은} 필요한 양만 나눠 받을게.
> 구해 볼게 = 고마워. {item:은} 만나서 건넬 수 있어.
> 여분이 없어 [later] = 네 가방에도 {item:이} 빠듯하구나.
{item:이} 조금이라도 더 있으면 도움이 돼.
지금 필요한 건 {item} {n}개야. 좀 나눌 수 있어?
> 지금 줄게 [give] = 고마워. {item:은} 받을 수 있는 만큼만 받을게.
> 가방 보기 [trade] = 서로 옮길 수 있게 가방을 열었어.
> 나중에 [later] = {item} 얘기는 좀 있다가 할게.
{item:이} {n}개 모자라서 기다리는 중이야.
내 일에 필요한 {item:이} {n}개 부족해.
#say.help.queue
다음 연구 하나 골라 줄래?
> 내가 고를게 [tech] = 연구 화면을 열었어. 다음 연구를 고를 수 있어.
> 네가 정해 [pick] = 그래. 다음에 할 연구를 정했어.
> 나중에 [later] = 알았어. 다음 기술 얘기는 나중에 할게.
연구 목록이 비었어. 뭐 하나 넣어 줘.
> 목록 보여 줘 [tech] = 지금 연구 목록을 볼 수 있게 열었어.
> 네가 넣어 [pick] = 연구할 기술을 하나 골랐어.
> 일단 비워 둬 [later] = 응. 연구 목록 얘기는 잠시 미룰게.
지금 아무 기술도 연구하지 않고 있어.
다음에 뭘 연구할지 정해 줘. 목록이 비었어.
> 직접 볼게 [tech] = 기술을 직접 고를 수 있게 연구 화면을 열었어.
> 네가 골라 [pick] = 알았어. 쓸 만한 걸로 고를게.
> 아직 몰라 [later] = 그래. 연구할 기술은 천천히 정해.
다음 연구가 비어 있어. 연구 화면에서 정할 수 있어.
연구 화면에서 다음 연구를 골라 줘.
> 연구 창 열어 줘 [tech] = 응. 연구 화면에서 다음 기술을 고를 수 있어.
> 네가 맡아 [pick] = 연구 목록에 다음 기술을 넣었어.
> 지금은 쉬자 [later] = 그래. 한동안은 다음 기술을 묻지 않을게.
연구하고 싶은 거 있으면 목록에 넣어 줘.
> 목록 볼게 [tech] = 지금 고를 수 있는 기술은 연구 화면에 나와.
> 알아서 해 [pick] = 지금 할 만한 연구를 하나 정했어.
> 나중에 볼게 [later] = 그래. 연구 목록은 나중에 봐도 돼.
연구 목록에 다음 기술이 없어서 연구가 멈춰 있어.
연구 목록이 비어 있네. 내가 하나 고를까?
> 네가 골라 [pick] = 지금 연구할 수 있는 것부터 골라 볼게.
> 직접 볼게 [tech] = 연구 화면을 열었어. 다음 기술을 고르면 돼.
연구 목록이 비었네. 다음 기술을 고를 수 있게 열어 줄까?
> 목록 열기 [tech] = 연구 목록을 볼 수 있게 열어 뒀어.
> 잠깐만 [later] = 당분간 다음 연구 얘기는 미룰게.
#say.help.cube
연구에 쓸 {item:이} 부족해 보여. 연구부터 볼까?
> 생산 목표 [goal] = 동료 창에서 생산할 물건을 정할 수 있어.
> 연구부터 볼래 [tech] = 지금 하는 연구가 연구 화면에 나와.
> 나중에 [later] = 알았어. 연구 재료 얘기는 다음에 할게.
연구에 쓸 {item:이} 모자라 보여. 공장을 점검해 볼까?
> 점검해 줘 [inspect] = 재료가 끊긴 설비가 있는지 살펴볼게.
> 목표로 잡을래 [goal] = 동료 창에서 생산 목표를 바꿀 수 있어.
> 지금은 어려워 [later] = 그래. {item} 공장은 나중에 봐도 돼.
연구에 쓸 {item:이} 잘 안 들어오나 봐. 연구 화면을 열까?
> 공장 점검 [inspect] = 멈춘 기계가 있는지 공장을 점검할게.
> 연구 볼래 [tech] = 응. 연구 화면에 현재 연구가 보여.
> 다음에 [later] = 그래. 연구 재료 얘기는 잠시 미룰게.
{item:은} 연구소에 직접 넣을 수도 있어.
지금 연구엔 {item:이} 들어가. 좀 모자라 보여.
연구에 쓸 {item:이} 모자라 보여. 지금 연구부터 볼까?
> 연구 볼게 [tech] = 연구 화면을 열었어. {item:이} 필요한 기술이야.
> 일단 미뤄 [later] = 그래. 연구 얘기는 다음에 하자.
{item} 공급이 늦는 것 같아. 공장부터 살펴볼까?
> 공장부터 [inspect] = 응. 멈춰 있는 기계부터 살펴볼게.
> 목표 바꾸자 [goal] = 목표를 다시 고를 수 있게 동료 창을 열었어.
> 나중에 보자 [later] = 알았어. {item} 생산은 나중에 봐도 돼.
연구에 쓸 {item:이} 모자란 것 같아. 연구 목록을 볼까?
> 열어 줘 [tech] = 지금 연구에 들어가는 재료를 볼 수 있게 열었어.
> 나중에 볼게 [later] = {item} 얘기는 당분간 미뤄 둘게.
연구소 쪽에서 {item:을} 기다리는 것 같아.
연구가 더딘데 {item} 들어오는 양부터 확인하면 좋겠어.
#say.help.free
하고 싶은 거 해. 따로 맡길 건 없어.
> 건설 같이 하자 [build] = 그래. 같이 지을 설비부터 확인할게.
지금은 부탁할 거 없어. 하고 싶은 거 해.
급한 건 없어. 네가 하려던 거 해.
따로 맡길 건 없어. 같이 좀 걸을까?
> 나 따라와 [follow] = 응. 네가 앞장서면 따라갈게.
> 잠깐 이리 와 [come] = 네 옆에 가서 잠깐 기다릴게.
> 혼자 다닐래 = 그래. 그럼 각자 다니자.
당장 급한 일은 없어. 좀 쉬어도 돼.
지금은 안 도와줘도 돼. 하던 거 계속해.
짓고 싶은 거 있으면 지금 지어. 난 괜찮아.
지금은 괜찮아. 우주 구경이라도 하고 와.
지금은 나 혼자 할 수 있어. 고마워.
#hint.ghost
네 가방에 {item:이} 없어. 지을 자리는 {n}곳 이상 남았어.
네 {item} 다 떨어졌나 봐. 지을 게 적어도 {n}개 남았는데.
{item:이} 없어서 건설 드론이 못 짓고 있어.
{item} 지을 자리는 있는데, 네 가방에 {item:이} 없네.
가방에 {item:을} 채우면 건설 드론이 쓸 수 있어.
{item} 놓을 자리가 {n}곳은 남았어. 네 가방엔 하나도 없네.
> 구해 올게 = {item:을} 가져오면 건설 드론이 쓸 수 있겠네.
> 목표 보자 [goal] = 동료 창에서 모아 올 물건을 목표로 정할 수 있어.
> 그냥 둘래 = 그럼 {item} 놓을 자리는 당분간 비어 있겠네.
네 가방에 {item:이} 없네. 아직 {n}개는 지어야 하는데.
네가 잡은 자리 중에 {item:이} 필요한 곳이 {n}곳은 돼. 가방에 하나도 없네.
네 가방엔 {item:이} 없는데 지을 곳은 {n}곳 이상 남았어.
{item} 지을 자리 {n}곳은 아직 비었어. 네 가방에도 {item:이} 없어.
네가 지으려는 {item:이} 가방에 안 보여. 기다리는 곳이 {n}곳은 돼.
#hint.grid
네 {item:이} 전력망에 연결되지 않았어.
> 전기 연결해 줘 [link] = {item:을} 전력망에 연결해 볼게.
> 내가 할게 = 그래. 근처에 테슬라 타워를 세우면 돼.
> 그대로 둬 [later] = 알았어. 전력망 연결은 나중에 얘기할게.
네 {item}에 전기가 안 닿아. 테슬라 타워가 더 필요할 수도 있겠어.
{item} 하나가 안 켜져. 전력망에 안 이어졌나 봐.
{item} 하나가 전력망에서 빠졌어. 내가 이어 줄까?
> 이어 줘 [link] = 가까운 전력망까지 이어 볼게.
> 내가 볼게 = 그래. 테슬라 타워가 닿는 거리인지 보면 되겠네.
> 나중에 [later] = 응. 연결 얘기는 다음으로 미룰게.
{item:이} 전력망에 연결돼 있지 않아. 내가 연결할까?
> 네가 이어 줘 [link] = {item} 근처에 테슬라 타워 놓을 자리부터 볼게.
> 내가 놓을게 = 응. {item}까지 전기가 닿게 해 줘.
> 일단 보류 [later] = 그럼 전기 연결은 나중에 얘기하자.
{item:이} 전력망 밖에 있어서 안 돌아가.
전력망 밖에 {item:이} 하나 있던데, 일부러 둔 거야?
> 연결해 줘 [link] = 네 {item:을} 전력망에 이어 볼게.
> 아직 안 써 [later] = 그래. {item:은} 아직 연결하지 않을게.
네 {item:은} 전력망에 연결되지 않아서 전기를 못 받아.
> 네가 연결해 [link] = 알았어. {item}까지 테슬라 타워로 이어 볼게.
> 직접 볼게 = 그래. {item} 근처에 전기가 닿는지 보면 돼.
> 나중에 [later] = 그래. {item} 연결은 나중에 해도 돼.
네 {item:이} 전력망에서 빠져 있어. 테슬라 타워가 닿는지 봐야겠어.
전기가 닿지 않는 {item:이} 있어. 전력망에 안 붙었네.
네 {item:은} 전력이 남아도 그쪽까지 못 받아. 전력망 밖이야.
{item:이} 전력망에 안 붙어 있어. 내가 연결을 맡아 볼까?
> 연결해 줘 [link] = {item} 쪽으로 전기를 이을 자리가 있는지 볼게.
> 그대로 둬 [later] = 그래. {item} 전기 연결은 미뤄 둘게.
#hint.recipe
저 {item:은} 아직 제조법이 없네.
네 {item:은} 제조법이 비었어. 지금 정할 생각이야?
> 지금 정할게 = 제조법을 정하면 재료를 넣을 수 있겠네.
> 나중에 쓸 거야 = 그래. 그럼 그냥 두면 되지.
{item} 하나가 놀고 있어. 뭘 만들지 안 정했더라.
네 {item:은} 제조법이 있어야 돌아가.
저 {item}에 제조법이 없어. 옆 기계랑 같으면 설정을 복사해.
{item:은} 재료가 와도 제조법이 없으면 안 돌아가.
저 {item:은} 제조법을 일부러 안 정한 거야?
> 예비야 = 그래. 쓸 때 정하면 되지.
> 바로 쓸 거야 = 그럼 제조법부터 골라.
네 {item} 중에 제조법을 정하지 않은 게 있어.
네 {item:은} 뭘 만들지 정하기 전까지 쉴 거야.
네가 놓은 {item} 중에 제조법이 빈 게 있어.
네 {item} 제조법 칸을 보니 아직 비어 있네.
네 {item:이} 쉬고 있어. 제조법이 없어.
네 {item:은} 재료를 보내도 제조법부터 골라야 시작할 수 있어.
네가 지은 {item:은} 뭘 만들지 아직 안 정해져 있어.
#hint.hydrogen
{item} 세 대에 수소가 잔뜩 쌓였어.
수소가 쌓였어. 정제유도 같이 막힐 수 있겠어.
쌓인 수소를 빼내면 정제유도 다시 나올 수 있어.
정제유 생산이 느려졌다면 쌓인 수소부터 확인해 봐.
수소가 쌓였네. 수소를 빼낼 벨트를 더 깔 거야?
> 벨트 더 놓을래 = 그럼 벨트로 수소를 더 빼낼 수 있겠네.
> 직접 덜어낼게 = 수소를 꺼낸 만큼 설비에 여유가 생기겠네.
> 아직 몰라 = 그럼 쌓인 수소를 어디에 쓸지부터 생각해 보자.
수소가 필요하면 정제유 만드는 곳에 쌓인 걸 써도 되겠네.
{item}에 수소가 쌓여 있어. 정제유도 같이 멈출 수 있겠네.
수소가 쌓여서 원유를 정제하는 쪽까지 밀릴 것 같아.
원유 정제소에서 수소가 안 빠지면 정제유도 못 만들어.
정제유랑 같이 나오는 수소가 쌓였어. 내보낼 길이 좁은가 봐.
#hint.fuel
발전기 {n}대에 연료가 없어.
> 연료 넣어 줘 [fuel] = 발전기에 연료를 넣어 볼게. 한 번에 열 대까지야.
> 내가 채울게 = 고마워. 그럼 전기가 좀 낫겠네.
> 나중에 [later] = 발전기 연료 얘긴 당분간 미룰게.
발전기 {n}대가 꺼졌어. 연료가 안 오나 봐.
발전기 {n}대에 연료가 없네. 좀 채울까?
> 네가 채워 [fuel] = 응. 발전기 열 대까지 연료를 채워 볼게.
> 내가 넣을게 = 연료가 떨어진 발전기는 {n}대야.
> 일단 놔둬 [later] = 당분간 발전기 연료는 안 물을게.
발전기 {n}대에 연료가 없어. 내가 보충해 볼까?
> 직접 넣을게 = 그럼 발전기 연료는 네가 채우는구나. 고마워.
> 네가 넣어 줘 [fuel] = 내가 발전기에 연료를 보탤게. 한 번에 열 대까지 돼.
> 나중에 [later] = 발전기 연료 얘기는 좀 미뤄 둘게.
연료가 없어서 멈춘 발전기가 {n}대야.
연료가 떨어진 발전기가 여럿이야. 내가 연료 좀 가져갈까?
> 연료 부탁해 [fuel] = 한 번에 발전기 열 대까지 연료를 넣을 수 있어.
> 지금은 괜찮아 [later] = 그럼 연료 보충은 나중에 얘기하자.
발전기 {n}대는 연료를 보태야 전기를 만들 수 있어.
전력망에 든 발전기 중 {n}대에 연료가 떨어졌어.
발전기 {n}대가 연료를 못 받고 있어.
연료칸이 빈 발전기가 {n}대야. 전력에도 영향이 있겠어.
발전기 {n}대는 연료가 있어야 다시 돌겠네.
발전기 {n}대가 연료를 기다려. 내가 연료 좀 채울까?
> 연료 부탁해 [fuel] = 채울 수 있는 발전기부터 찾아볼게.
> 내가 채울게 [later] = 응. 발전기 연료는 네게 맡길게.
#hint.station
{item}에 화물 드론이 한 대도 없네.
> 화물 드론 넣어 줘 [drones] = 내가 {item}에 화물 드론을 넣어 볼게.
> 내가 넣을게 = 화물 드론을 넣으면 이 화물 정거장에서도 물건을 보낼 수 있겠네.
> 필요 없어 [later] = 그럼 화물 드론 얘기는 당분간 접어 둘게.
{item}에 화물 드론이 없네. 나중에 쓸 거야?
> 네가 넣어 [drones] = 응. 화물 정거장에 화물 드론을 좀 보태 볼게.
> 직접 넣을게 = 응. {item}에 화물 드론을 넣어 주면 돼.
> 나중에 쓸 거야 [later] = 그럼 화물 드론은 나중에 얘기하자.
{item}에 화물 드론이 한 대도 없어. 전기는 들어오는데.
이 화물 정거장엔 화물 드론이 없는데, 다른 데서 오게 할 거야?
> 다른 데서 와 = 다른 화물 정거장에서 보내면 여긴 없어도 돼.
> 여기도 넣어 줘 [drones] = 그래. 내가 화물 드론을 더 가져가 볼게.
> 일단 놔둬 [later] = 그래. 화물 드론을 넣는 건 일단 미룰게.
{item}에 화물 드론이 없는데 내가 가져다줄까?
> 넣어 줘 [drones] = {item}에 화물 드론을 가져다 놓을게.
> 직접 할게 = 그럼 {item}에 화물 드론 넣는 건 네게 맡길게.
> 나중에 [later] = 알았어. 화물 드론은 한동안 안 물을게.
{item}에 화물 드론이 없어. 다른 화물 정거장에서 보내야겠네.
네 {item} 쪽엔 화물 드론이 비어 있네.
네 {item:은} 지금 직접 보낼 화물 드론이 없어.
{item} 안에 화물 드론이 하나도 안 보여.
네 {item:은} 화물 드론이 없어서 직접 가지러 갈 수가 없어.
#hint.box
네 {item:이} 꽉 찼어.
{item}에 {what:을} 더 넣을 자리가 없어.
네 {item}에 더 넣을 자리가 안 보이네.
{item}에 빈칸이 없어. 상자 더 놓을 생각이야?
> 위에 쌓을래 = 상자를 위로 쌓으면 땅을 아낄 수 있지.
> 내가 꺼낼게 = 물건을 꺼낸 만큼 상자에 자리가 나겠네.
> 그대로 둘래 = 상자가 꽉 차 있어도 괜찮구나.
상자가 꽉 차서 들어오던 게 막혔어.
분류기로 물건을 넣던 상자가 꽉 찼네.
꽉 찬 {item}에서 물건을 꺼내면 다시 들어올 수 있어.
{item} 하나가 꽉 찼어. 모아 두는 거면 그냥 둬.
네 {item:은} 물건이 꽉 차서 더 넣기 어렵겠어.
네가 쓰는 {item} 안에 빈칸이 안 보이네.
네 {item:이} 다 찼네. 앞에서 더 보내도 밀리겠어.
내가 본 {item:은} 물건이 들어갈 데가 없어.
#joint.drop
{item} 생산이 최근 평균의 반도 안 됐어.
{item:이} 아까보다 훨씬 덜 나와. 어디 막혔나.
{item} 생산량이 분당 {n}개로 줄었어.
{item} 생산량이 최근 평균의 절반 밑으로 내려갔어.
{item:이} 잘 안 나와. 이대로면 곧 모자라겠어.
{item} 생산량이 절반 아래로 줄었어. 일부러 줄인 거야?
> 줄였어 = {item} 생산량을 조절한 거구나.
> 아니 = 그럼 {item} 쪽은 재료나 전기가 끊긴 걸지도 몰라.
{item} 생산량이 평소의 절반에도 못 미쳐.
{item} 생산이 줄었네. 일부러 그런 거야?
> 조절했어 = {item} 생산을 일부러 줄인 거구나.
> 건드린 적 없어 = 그럼 {item} 생산 설비에 문제가 생긴 걸 수도 있겠네.
#joint.batch
아까 지은 기계 {n}대가 같이 도는 걸 봤어.
새 기계 {n}대가 한꺼번에 돌더라. 전기도 꽤 쓰겠어.
네가 한 번에 배치한 기계 {n}대가 다 돌아가더라.
새로 지은 기계 {n}대 중에 쉬는 게 하나도 없더라.
새 기계 {n}대가 한꺼번에 일하는 걸 확인했어.
방금 확인한 설비 {n}대 중엔 멈춘 게 없었어.
아까 지은 공장에서 기계 {n}대가 동시에 돌아가더라.
설계도로 세운 기계 {n}대가 한꺼번에 돌아가는 걸 확인했어.
방금 보니까 설계도에 있던 기계 {n}대가 동시에 일하더라.
설계도로 지은 기계 {n}대가 다 같이 움직이는 걸 봤어.
네가 설계도로 놓은 기계 {n}대가 한꺼번에 도는 걸 봤어.
설계도에 있던 기계 {n}대가 동시에 돌아가는 걸 봤어.
방금 돌아가는 걸 본 설비가 {n}대야. 아까 그 설계도로 지은 거야.
#hint.craft
손으로 만들려던 {item:이} 상자에 {n}개 이상 있더라.
{item} 급하면 상자에 {n}개 이상 있어.
제작 목록에 넣은 {item:이} 상자에도 {n}개는 있어.
{item} 급하면 상자에서 꺼내 써. {n}개는 있더라.
{item} 더 필요해? 상자 하나에 {n}개는 있던데.
> 좀 더 필요해 = 상자에 있는 {item}도 꺼내 써.
> 충분해 = 그럼 상자에 있는 {item}만으로도 되겠네.
제작 목록에 넣은 {item} 수량만큼은 상자에도 있어.
{item} 만들기 전에 상자부터 봐. 꽤 들어 있어.
네가 만들고 있는 {item:이} 상자에도 {n}개는 있어.
{item:을} 만들고 있네. 상자에도 적어도 {n}개 있어.
{item:은} 상자에 {n}개 이상 모여 있어. 직접 만드는 수고를 덜 수도 있겠네.
네 제작 목록에 든 {item:이} 상자에 {n}개는 보이네.
#hint.duplicate
내 공장에 남는 {item:이} 있어. 네가 써도 돼.
{item:은} 내 공장에도 좀 쌓여 있어. 갖다 써.
네가 만들려는 {item:이} 내 설비에도 쌓여 있어.
{item} 모자라면 내가 만든 것도 가져가.
네가 만들려는 {item:은} 내 공장에도 남아 있어.
네 {item:이} 나올 때까지 내 공장에 있는 걸 써도 돼.
너도 {item} 만드는구나. 내 공장엔 조금 남았어.
{item} 만드는 곳을 나도 갖고 있어. 같이 쓸 수 있겠네.
{item:은} 내 공장에서도 나오고 있어.
네 쪽에도 {item:이} 필요하구나. 내 공장에 여분이 있어.
{item} 만들던 설비가 내 쪽에도 있어.
#session.tally
이번에 둘이 지은 설비가 모두 {what}개야.
이번에 네가 설비 {n}개를 지었고, 난 {m}개 지었어.
저장한 김에 세어 보니 네가 지은 설비가 {n}개야. 벨트까지 쳐서.
이번에 내가 지은 설비는 {m}개야. 벨트까지 다 합쳐서.
저장했네. 이번에 난 설비 {m}개 지었어.
이번엔 나도 설비 {m}개나 지었어. 네가 지은 건 {n}개고.
네가 벌써 설비 {n}개나 지었네. 내가 본 것만.
내가 설비 {m}개 지었어. 네가 지은 것까지 합치면 {what}개야.
둘이 지은 설비 {what}개 중에 네가 지은 게 {n}개야.
이미 철거한 설비까지 세면 둘이 {what}개를 지었네.
#joint.fuel
네 연료칸이 비었어. 너무 멀리 가지 마.
네 연료칸이 비었어. 가방에 연료 있어?
> 가방에 있어 = 그럼 연료칸으로 옮겨. 그래야 쓸 수 있어.
> 다 썼어 = 가방에도 연료가 없구나. 남은 에너지를 아껴야겠네.
네 에너지가 {n}% 남았어. 넣을 연료 있어?
> 있어 = 다행이다. 지금 넣어 둬.
> 다 비었어 = 그럼 가까운 데만 다녀와.
연료 없이 날고 있네. 남은 에너지는 {n}%야.
네 연료칸에 아무것도 없어. 가방에 있으면 넣어 둬.
네 에너지가 {n}%야. 연료칸은 비었고.
멀리 갈 거면 연료부터 챙겨. 지금 비었어.
네 연료칸이 비었어. 가속할 때 에너지를 좀 아껴야겠네.
가방에 연료가 있어도 연료칸이 비면 쓸 수 없어.
네 연료칸이 비었어. 태우던 연료도 다 썼네.
네 에너지가 {n}% 남았어. 가방에 연료 있어?
> 가방에 있어 = 가방에 든 연료를 연료칸으로 옮기면 되겠네.
> 없어 = 그럼 남은 에너지 {n}%로 가야겠네.
#hint.ammo
{item} 탄약이 떨어졌어.
탄약 없는 포탑이 {n}대야.
포탑에 탄약이 없어. 공격받으면 위험해.
{item:은} 탄약이 없어서 한 발도 못 쏴.
{item:이} 비었어. 넣을 탄약 있어?
> 내가 채울게 = 그럼 포탑 탄약은 네가 채우는 걸로 알게.
> 없어 = 탄약이 없다면 좀 만들어 두는 게 좋겠네.
{item}에 남은 탄약이 안 보여. 공급이 끊겼을지도 몰라.
{item}에 탄약 좀 미리 넣어 두는 게 좋겠어.
지금 {item:은} 장식이야. 탄약이 없거든.
네 포탑 중에 탄약이 빈 게 있어.
{item} 쪽에 탄약이 없어. 지금 공격이 오면 곤란하겠어.
탄약을 못 받는 포탑이 있네. 벨트가 멈췄을지도 몰라.
탄약이 떨어진 포탑이 보여. 지금은 쏘기 어렵겠어.
네 {item:은} 탄약이 모자라서 쏠 수가 없겠어.
#joint.base
다크 포그 기지가 {what} 없어졌어.
적 기지 있던 자리에 뭐 지을 거야?
> 발전기 생각 중 = 기지 자리에 지열 발전기를 놓을 수 있으면 좋겠네.
> 그냥 두려고 = 그래. 급할 건 없지.
{planet}의 다크 포그 기지가 줄었어.
다크 포그 지상 기지가 {n}곳 줄었어.
적 기지가 {n}곳 줄었어. 이제 좀 편하게 짓겠다.
{planet}에서 적 기지가 하나둘 없어지네.
{planet}에서 다크 포그 지상 기지가 {n}곳 줄었어.
다크 포그 지상 기지가 줄었네. 빈터에 뭐 지을 거야?
> 공장 지을래 = 다크 포그가 있던 자리에 공장을 지을 거구나.
> 그냥 둘래 = 다크 포그가 있던 자리는 비워 둘 거구나.
다크 포그 기지가 줄었네. 아직 주변은 조심해야겠어.
#say.progress.done
맡긴 일은 다 끝났어.
목표 진행률 100%야. 다 했어.
맡은 목표는 달성했어. 다음 목표도 동료 창에서 정할 수 있어.
이번 목표는 마쳤어. 다음 목표 볼래?
> 보자 [goal] = 동료 창에서 새로 할 일을 고를 수 있어.
> 끝났으면 됐어 = 그래. 그럼 좀 쉴게.
이번 목표는 끝까지 다 했어.
목표는 이미 다 이뤘어. 더 할 건 없어.
이번 목표는 벌써 다 끝냈어.
맡은 일을 마쳤어. 다음에 할 일 있어?
> 할 일 있어 [goal] = 그럼 동료 창에서 다음에 맡길 일을 정하면 돼.
> 이리 와 [come] = 알았어. 일도 끝났으니 네 쪽으로 갈게.
> 없어 = 그래. 다음 일은 천천히 정해도 돼.
이번 목표는 달성했어. 다음 일은 아직 안 정했네.
맡은 일은 마쳤어. 다음 목표를 정할까?
> 새 목표 [goal] = 다음에 할 일을 정할 수 있게 동료 창을 열었어.
> 여기까지 [later] = 새 일은 당분간 묻지 않을게.
이번 목표는 끝까지 마쳤어. 다 된 거야.
지금 맡은 일은 다 끝났어. 진행률로는 100%야.
#launch.missing
다이슨 스피어 설계에서 빠진 부분이 있어. 목표를 다시 볼까?
> 목표 정할게 [goal] = 스피어 목표를 다시 정할 수 있어.
> 설계 볼게 [sphere] = 스피어 설계 창을 열었어. 빠진 부분을 확인할 수 있어.
> 나중에 [later] = 스피어 목표 얘기는 나중에 하자.
스피어 설계가 달라져서 지금 목표로는 공사를 계속하기 어려워.
스피어 설계가 바뀌어서 발사를 멈췄어.
내가 짓던 스피어 층이 달라졌어. 한번 봐 줄래?
> 층부터 볼게 [sphere] = 스피어 설계 화면에서 층을 볼 수 있어.
> 목표 다시 줄게 [goal] = 동료 창에서 스피어 목표를 다시 정할 수 있어.
> 그냥 둬 [later] = 알았어. 스피어 목표 얘기는 당분간 미룰게.
스피어 설계가 달라져서 이어 지을 수가 없어.
스피어를 이어서 지으려면 목표를 다시 정해 줘.
> 목표 열어 줘 [goal] = 동료 창의 목표 목록에서 스피어를 고르면 돼.
> 일단 미루자 [later] = 그래. 스피어 목표를 바꾸는 건 잠시 미룰게.
짓던 스피어의 설계가 달라졌어. 설계 창 열어 줄까?
> 보여 줘 [sphere] = 이게 지금 남아 있는 스피어 설계야.
> 목표 바꿀게 [goal] = 스피어 목표를 바꿀 수 있게 동료 창을 열었어.
> 보류 [later] = 응. 당분간 스피어 설계 얘긴 안 꺼낼게.
스피어 설계가 달라져서 발사를 멈췄어.
스피어 설계에 빠진 부분이 있어. 동료 창에서 목표를 다시 볼까?
> 목표 다시 보기 [goal] = 동료 창을 열었어. 스피어 목표를 다시 정할 수 있어.
#launch.overlap
새 스피어 층을 놓으려는 자리가 기존 층에 너무 가까워.
새 스피어 층을 놓을 궤도가 기존 층이랑 겹쳐.
스피어 층 사이가 너무 좁아. 한번 봐 줄래?
> 층을 보자 [sphere] = 설계 화면 열었어. 층 사이를 봐 줘.
> 나중에 [later] = 알았어. 층 간격 얘기는 나중에 할게.
스피어 층 사이에 간격이 부족해서 발사를 미뤘어.
내 스피어 층을 놓을 자리에 다른 층이 있어.
> 간격 볼게 [sphere] = 스피어 설계 창을 열었어. 기존 층이 내 계획이랑 겹쳐.
> 나중에 볼래 [later] = 응. 스피어 층 간격은 다음에 보자.
스피어 층이 겹쳐서 발사를 못 하고 있어.
기존 스피어 층은 그대로 뒀어. 새 층을 놓을 간격이 안 나와.
스피어 층을 더 그릴 공간이 부족해. 설계를 같이 볼까?
> 열어 줘 [sphere] = 스피어 설계 창에서 층 사이의 간격을 볼 수 있어.
> 다음에 [later] = 응. 스피어 층은 나중에 보자.
스피어 층 사이에 간격이 더 있어야 새 층을 그릴 수 있어.
#launch.orbit
스피어에 새 층을 그릴 자리를 못 정했어.
스피어 층을 더 놓을 자리가 없어. 봐 줄래?
> 창 열어 줘 [sphere] = 궤도를 확인할 수 있게 스피어 설계 화면을 열었어.
> 좀 있다가 [later] = 그래. 스피어 궤도 얘긴 당분간 미룰게.
스피어에 층 하나 들어갈 자리가 있어야 시작할 수 있어.
지금 스피어 설계에는 내 층이 들어갈 데가 없어.
스피어에 쓸 궤도를 못 찾아서 발사를 미뤘어.
> 확인할게 [sphere] = 스피어 설계 화면에 지금 있는 층이 보여.
> 보류하자 [later] = 그래. 스피어 층 얘기는 당분간 안 할게.
스피어 층을 추가할 궤도가 마땅치 않아.
스피어에 새 층을 추가하기 어려워. 설계 화면을 볼까?
> 확인할게 [sphere] = 스피어 설계 창에서 각 층의 궤도를 볼 수 있어.
> 조금 뒤에 [later] = 알았어. 스피어 층 확인은 나중에 하자.
#save.read
내 작업 기록을 못 읽었어. 동료 창에 자세히 나와.
내 기록을 읽다가 막혔어. 전에 하던 일이 빠졌을 수 있어.
내 작업 기록이 안 읽혀. 다른 저장도 있어?
> 따로 있어 = 다른 저장 기록에는 내 작업이 남아 있을 수도 있어.
> 저장 하나뿐이야 = 내 기록이 안 읽혀서 전에 하던 일이 빠졌을 수 있어.
내 작업 기록을 못 읽었어. 새 이름으로 저장하면 이전 기록은 남아.
저장을 불러왔는데 내 기억이 일부 비었어.
하던 일이 기억 안 나. 내 기록 파일에 문제가 있나 봐.
#save.write
내 작업 기록을 저장하다가 오류가 났어.
게임을 저장했는데 내 작업 기록은 저장에 실패했어.
내 작업이 어디까지 저장됐는지 모르겠어.
저장한 파일에 내 작업 기록이 빠졌을 수도 있어.
내 작업 기록을 저장하지 못했어. 불러올 때 일부 작업이 빠질 수 있어.
내 작업 내용 중 일부가 저장되지 않았을 수 있어.
#order.delivered
{item} {n}개 다 줬어. 이제 스피어 마저 할게.
부탁한 건 네 가방에 넣었어. 난 스피어 하러 갈게.
배달 끝났어. 다시 스피어 지을게.
{item} {n}개 줬어. 이제 하던 일 할게.
{item} 잘 써. 난 스피어 이어서 할게.
{item} {n}개 배달했어. 이제 스피어 건설을 이어 갈게.
부탁한 만큼 다 줬어. 스피어는 이어서 할게.
#repair.wait
네가 짓는 데랑 겹칠까 봐 수리는 미뤘어.
근처에서 네가 짓고 있는 것 같아서 수리를 미뤘어.
> 자리 비워 둬 [keep] = 그래. 빠진 설비 자리는 이번 복구에서 뺄게.
> 복구해 줘 [restore] = 빠진 설비를 다시 놓아 볼게.
네 공사가 먼저야. 내 설비 수리는 미뤘어.
네가 짓는 중이니까 수리는 좀 이따 할게.
지금 수리하면 네 공사에 방해가 될 수도 있겠네.
수리를 미뤄 뒀어. 빠진 설비 자리는 비워 둘까?
> 응 [keep] = 그럼 빠진 설비 자리는 수리할 때 비워 둘게.
> 복구해 [restore] = 응. 빠진 설비를 다시 설치해 볼게.
네 공사랑 가까워서 내 설비 수리는 잠깐 미뤘어.
공사 중인 곳과 겹칠 수 있어서 내 설비 수리는 좀 미뤘어.
#slot.shared
화물 정거장에 새로 등록한 물건은 그대로 써도 돼.
내 화물 정거장 빈칸 써도 돼. 나도 계속 쓸게.
화물 정거장에서 네가 설정한 칸은 안 건드릴게.
화물 정거장 빈칸에 뭐 넣었네. 그대로 둘게.
내 화물 정거장에 새 품목을 추가했네. 같이 쓰면 되겠어.
화물 정거장에 빈자리가 있어서 네가 추가한 품목은 그대로 뒀어.
화물 정거장 하나를 나눠 쓰면 되겠다. 난 괜찮아.
화물 정거장에 비어 있던 칸이야. 새 설정은 그대로 둘게.
#slot.taken
내가 쓰던 화물 정거장 칸을 바꿨네. 그럼 네가 써.
내가 쓰던 화물 정거장 설정이 바뀌었네. 그 자리는 네가 써.
화물 정거장 칸 바꾼 거 봤어. 되돌리진 않을게.
화물 정거장 칸이 바뀌어서 내 공장에 영향이 있을 수 있어.
네가 바꾼 화물 정거장 칸은 이제 내가 안 쓸게.
화물 정거장에서 내 물건이 빠졌네. 그 칸은 네가 써.
#home.parked
{planet} 공장 일은 잠깐 멈췄어.
스피어 목표가 바뀌어서 {planet} 공장 일은 미뤘어.
{planet}에서 하던 일은 기억해 뒀어. 돌아가면 이어서 할게.
지금은 새 행성이 먼저라 {planet} 일은 미뤘어.
{planet} 공장은 그대로 있어. 새로 짓는 것만 멈췄어.
두 행성에서 한꺼번에 지을 순 없어서 {planet} 공장은 미뤘어.
이번 목표가 다른 데라서 {planet} 공사는 쉬어.
#home.resumed
{planet} 공장 일을 다시 시작할게.
{planet}에서 하던 일을 이어서 할게.
{planet} 공장 기록을 찾았어. 하던 일을 이어 갈게.
미뤄 뒀던 {planet} 공사를 다시 할 거야.
{planet}에 두고 온 공장으로 돌아왔어.
{planet}에서 어디까지 했는지 기억하고 있어.
{planet} 공장도 다시 볼 때가 됐네.
{planet} 공장은 오랜만이네. 하던 데부터 할게.
#launch.stuck
로켓 생산에 필요한 {item} 공급이 빠듯해 보여.
로켓 재료를 살펴보니 {item:이} 모자라 보여.
로켓 생산이 더뎌. {item} 공급이 늦는 것 같아.
로켓 준비가 늦네. {item} 공급이 부족한 것 같아.
로켓 재료 중에서 {item} 공급이 빠듯해 보여.
로켓 생산이 더디네. {item:이} 더 필요해 보여.
로켓 생산이 더뎌서 살펴봤어. {item:이} 부족한가 봐.
지금은 로켓 만드는 데 쓸 {item:이} 부족해 보여.
로켓이 잘 안 나오네. {item} 공급이 부족할 수도 있어.
로켓 쪽은 {item}부터 더 있어야 할 것 같아.
{item} 공급이 뜸하면 로켓도 덜 나오겠어.
{item:이} 제때 안 들어오면 로켓 생산도 늦어지겠네.
#coop.release
네 {item} 벨트 끝은 이제 안 쓸게.
{item} 받던 벨트 끝은 이제 네가 다른 데 연결해도 돼.
네 벨트 끝에서 내 화물 정거장으로 물건을 보내던 건 그만뒀어.
네 벨트 끝에선 이제 {item} 안 가져가.
네 벨트 끝에서 {item:을} 가져오는 건 여기까지야.
네 벨트 끝에 오는 {item:은} 이제 네가 다 써도 돼.
네 {item} 벨트 끝을 비워 뒀어.
네가 쓰던 {item} 벨트 끝에서 난 손 뗐어.
네 벨트에서 {item} 받던 곳은 이제 네가 써도 돼.
내가 쓰기로 했던 {item} 벨트 끝은 다시 네 몫이야.
{item} 실린 네 벨트 끝은 더 안 쓸 거야.
네 {item} 벨트 끝에 잡아 둔 자리는 포기했어.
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
응. 네 근처로 가 볼게.
네 쪽으로 가 볼게. 오래 머물진 못해.
네가 있는 곳까지 갈 길을 찾아볼게.
네 옆에 도착하면 잠깐 기다릴게.
알았어. 지금 네 옆으로 가 볼게.
지금 갈게. 뭐 필요한 거 있어?
> 응, 가방 보자 [trade] = 물건 교환 창을 열었어. 내 가방도 볼 수 있어.
> 그냥 와 = 그래. 네가 있는 곳으로 가는 중이야.
여기는 {me}. 지금 네 쪽으로 갈게.
네 쪽으로 걸어갈 수 있는 데까지 가 볼게.
네 옆으로 갈게. 물건 건네기도 편하겠네.
같은 행성에 있으니 네 쪽으로 가 볼게.
네 쪽으로 갈게. 길이 막히면 돌아갈 수 있나 볼게.
네가 있는 데로 갈게. 조금만 기다려.
하던 일 멈추고 갈게.
네가 있는 곳으로 움직여 볼게.
네가 있는 쪽으로 잠깐 움직여 볼게.
네가 있는 쪽으로 잠깐 갈게. 멀면 좀 걸릴 수 있어.
가까이 가 볼게. 네 옆에서 오래 기다리진 못해.
#say.follow
그래. 조금 떨어져서 따라갈게.
앞장서. 뒤따라갈게.
땅에선 네 뒤를 따라 걸을게.
이 행성에선 네가 가는 쪽으로 따라갈게.
네가 움직이는 쪽으로 따라갈게.
따라갈게. 내 위치도 표시해 둘까?
> 표시해 줘 [mark] = 표시했어. 멀어져도 보일 거야.
> 그냥 갈게 = 그래. 위치 표시 설정은 그대로 두고 따라갈게.
응. 네가 서면 나도 근처에서 멈출게.
네가 방향을 바꾸면 나도 따라갈게.
이 행성에선 네 뒤를 따라갈게.
가까이 따라가면 물건 나누기도 쉽겠네.
따라갈게. 네가 오래 멈춰 있으면 따로 움직일 수도 있어.
따라갈게. 너무 높이 날면 못 쫓아가.
네가 움직이는 쪽으로 나도 따라가 볼게.
이제부터 네 뒤를 따라갈게.
네 근처에서 같이 움직여 볼게.
너무 붙진 않고 따라갈게.
#say.work
응. 내가 맡은 일부터 확인할게.
응. 이제 일하러 갈게.
알았어. 하던 일부터 볼게.
이제 널 따라다니지 않고 내 일을 볼게.
하던 일이 남아 있으면 마저 할게.
그럼 동행은 멈추고 내 일을 볼게.
그래. 공장으로 돌아갈게.
응. 하던 거 마저 할게.
그래. 이제 내 일을 계속할게.
따라가던 건 그만두고 내가 맡은 일을 볼게.
다시 내 작업으로 돌아갈게.
#say.cannot.come
지금은 못 가. {what}.
{what}. 지금은 가기 어려워.
미안, 지금은 안 돼. {what}.
{what}. 지금은 네 옆으로 못 가.
지금은 갈 상황이 아니야. {what}.
{what}. 그래서 지금은 못 가.
지금 네 쪽으로 가긴 어려워. {what}.
{what}. 그래서 지금은 합류를 못 해.
지금은 너한테 가는 게 어렵겠어. {what}.
#escort.end
이제 난 내 일 하러 갈게.
난 이제 널 따라가는 걸 멈출게.
이제 네 곁을 떠나서 따로 움직일게.
같이 이동하는 건 끝났어. 이젠 따로 움직일게.
난 여기까지만 같이 갈게.
한참 같이 다녔네. 이제 일하러 갈게.
#hint.drain
네 {what}에 {item} {n}개가 있어. 잠깐 보관 한도를 낮출까?
> 줄여 줘 [give] = 네 화물 정거장의 {item} 보관 한도를 낮췄어.
> 그대로 둬 [keep] = 응. {item} 보관 한도는 그대로 둘게.
{item:이} 모자라. 네 {what}에서 받는 양을 줄일까?
> 줄여 줘 [give] = {item} 한도를 재고에 맞춰 100개 단위로 낮췄어.
> 그대로 둬 [keep] = 응. 화물 정거장에서 {item:을} 계속 받게 둘게.
{item:이} 부족해. 네 {what}의 보관 한도를 잠시 낮춰도 돼?
> 줄여 줘 [give] = {item:을} 덜 받게 했어. 기존 재고는 그대로야.
> 그대로 둬 [keep] = 화물 정거장의 {item} 설정은 안 건드릴게.
네 {what}에 {item:이} 쌓였어. 당분간 덜 받게 할까?
> 줄여 줘 [give] = {item} 보관 한도를 잠시 낮췄어.
> 그대로 둬 [keep] = 그래. 네 화물 정거장의 {item} 한도는 그대로 둘게.
공장에 {item:이} 부족해. 네 {what}에서 받는 양을 줄여도 돼?
> 줄여 줘 [give] = 화물 정거장에서 {item} 보관 한도만 낮춰 놨어.
> 그대로 둬 [keep] = 알았어. 네가 정한 {item} 한도를 유지할게.
{item:이} 부족한데 네 {what}의 보관 한도를 잠깐 줄일까?
> 낮춰 줘 [give] = {what}에 받을 {item} 한도를 낮췄어.
> 그대로 [keep] = {what}의 {item} 설정을 그대로 뒀어.
#hint.drain.back
네 {what}의 {item} 한도를 다시 {n}개로 돌렸어.
네 {what}에 {item:을} 다시 {n}개까지 받을 수 있어.
네 {what}에 {item} 다시 {n}개까지 받게 해 뒀어.
네 {what}의 {item} 보관 한도를 원래대로 복구했어.
네 {what}에 {item:을} 더 받을 수 있어. 한도는 다시 {n}개야.
{item} 한도를 낮춰 뒀던 네 {what}에 다시 {n}개까지 들어가.
#hint.drain.stale
화물 정거장 상태가 달라져서 보관 한도를 그대로 뒀어.
아까와 조건이 달라져서 화물 정거장 설정을 바꾸지 않았어.
다시 확인해 보니 화물 정거장 한도를 낮출 수 없네.
지금은 화물 정거장에서 받는 양을 줄일 수 없어.
아까 제안한 화물 정거장 한도 변경은 취소됐어.
화물 정거장 한도를 바꾸지 못했어. 기존 설정은 그대로야.
#hint.plan
지을 게 많이 남았네. 도와줄까?
> 같이 지어 줘 [build] = 그래. 지을 수 있는 것부터 할게.
자리만 잡아 둔 게 꽤 많네. 같이 지을까?
> 건설 좀 도와줘 [build] = 알았어. 내 건설 드론으로 도울 수 있는지 볼게.
아직 못 지은 게 많네. 내 건설 드론도 보낼까?
> 응, 부탁해 [build] = 알았어. 네 계획에 필요한 재료부터 볼게.
네가 짓기로 한 설비가 여러 개 남았네.
> 같이 짓자 [build] = 네가 설비를 놓을 자리부터 확인할게.
남은 건설 계획이 많네. 같이 지어 볼까?
> 같이 지어 줘 [build] = 그래. 남은 설비 중 뭘 지을 수 있는지 볼게.
지을 게 많네. 내 건설 드론도 보낼까?
> 응, 거들어 줘 [build] = 알았어. 건설 드론을 보낼 준비부터 할게.
아직 짓지 못한 설비가 여럿이네. 같이 지을까?
> 같이 건설하자 [build] = 응. 네 계획대로 지을 수 있는지 볼게.
지을 게 아직 많네. 내 재료도 보탤까?
> 응, 같이 짓자 [build] = 그래. 쓸 만한 게 있나 볼게.
#help.done.build
건설 지원을 마쳤어. 내가 지은 설비는 {n}개야.
맡은 공사는 마쳤어. 설비 {n}개를 지었네.
같이 짓던 공사 끝났어. 내가 지은 건 {n}개야.
공사 끝났어. {n}개는 내가 지었어.
건설을 도우면서 내가 설치한 설비는 {n}개야.
네가 잡아 둔 대로 {n}개 지었어.
이번 공사에서 내가 지은 건 설비 {n}개야.
#help.part.build
공사를 멈췄어. 설비 {n}개가 남았어. {what}.
부탁한 것 중에 {n}개는 못 지었어. {what}.
부탁한 건물 {n}개를 아직 못 지었어. {what}.
공사하다가 설비 {n}개를 남겼어. {what}.
같이 짓던 설비 중 {n}개는 못 지었어. {what}.
남은 설비 {n}개는 지금 못 짓겠어. {what}.
#help.return.build
일을 마치고 보니 내 가방에 {what} 남았어.
> 가방 열어 줘 [trade] = 응. 내 가방에서 가져갈 물건을 골라 봐.
쓰고 남은 {what} 가져갈래?
> 남은 짐 볼게 [trade] = 응. 내 가방을 열어 줄게.
내 가방을 확인했어. 쓰고 남은 게 {what:이야}.
> 가방 보자 [trade] = 응. 내 가방에 든 물건을 보여 줄게.
일 끝나고 내 가방에 남은 건 {what:이야}.
> 짐 보여 줘 [trade] = 응. 남은 물건을 같이 보자.
내 가방에 {what} 남았는데 너한테 필요해?
> 가방 볼게 [trade] = 가져갈 물건은 내 가방에서 골라 줘.
{what} 남았어. 내 가방에서 꺼내 갈래?
> 열어 줘 [trade] = 응. 내 가방에서 필요한 만큼 가져가.
#help.done.fuel
발전기 {n}대에 연료 넣었어.
연료 다 넣었어. 발전기 {n}대야.
연료가 떨어졌던 발전기 {n}대에 연료를 넣었어.
부탁한 연료 넣고 왔어. {n}대 채웠어.
꺼져 있던 발전기 {n}대에 연료 채웠어.
이번에 연료를 보충한 발전기는 모두 {n}대야.
발전기 {n}대에 연료를 보탰어. 발전량은 더 봐야 해.
#help.done.drones
화물 정거장에 화물 드론 {n}대 넣고 왔어.
{item}에 화물 드론 {n}대를 옮겨 놨어.
{item}에 화물 드론 {n}대 넣었어.
화물 정거장에 새로 배치한 화물 드론은 {n}대야.
{item}에서 쓸 화물 드론 {n}대를 넣어 뒀어.
화물 정거장에 화물 드론 {n}대 넣었어. 출발할지는 더 봐야 해.
부탁한 화물 드론 넣었어. {n}대야.
화물 드론 {n}대 넣고 왔어. 가방이 가벼워졌네.
#help.done.link
{item:을} 전력망에 연결했어.
요청한 설비까지 전력망을 이었어.
{item}까지 전기가 닿도록 전력망을 이었어.
{item:을} 전력망에 이었어. 전기가 충분한지는 더 봐야 해.
{item} 쪽 전력망 연결을 마쳤어.
전력망 연결을 마쳤어. 공급량은 확인이 필요해.
#help.done.power
발전기 더 지었어.
요청한 전력망에 발전기를 추가했어.
발전량을 늘리려고 {item:을} 더 설치했어.
{item:을} 설치했어. 발전량은 더 봐야겠어.
부탁한 대로 발전기를 더 지었어.
전기 모자라던 곳에 발전기를 설치했어.
발전기를 늘렸어. 전기가 얼마나 나올지는 더 봐야 해.
#help.gone
부탁받은 곳을 다시 보니 상황이 바뀌어 있더라. 일단 멈췄어.
상황이 바뀌어서 네가 부탁한 일은 중단했어.
아까 부탁한 일은 지금 그대로 진행하기 어려워.
도움을 요청한 곳이 달라져서 작업을 멈췄어.
다시 보니 아까 부탁받은 대로 손볼 수가 없네.
지원 작업은 멈췄어. 처음이랑 상황이 달라졌거든.
다시 확인했더니 내가 손볼 대상이 달라졌어. 지원은 중단했어.
요청을 받았을 때랑 상태가 달라져서 지원을 중단했어.
다시 보니 지원할 곳이 달라졌네. 일단 작업을 중단했어.
#help.fail
부탁한 건 못 했어. {what}.
미안, 부탁한 건 끝까지 못 했어. {what}.
{what}. 그래서 부탁한 건 못 했어.
아까 부탁한 일은 안 되겠어. {what}.
{what}. 부탁한 건 이번엔 안 되겠어.
부탁한 일은 하다가 그만뒀어. {what}.
#repair.keep.reduced
{what:은} 다시 놓지 않고 남은 설비만 쓰기로 했어.
{what:은} 빼고 나머지만 돌릴게.
{what} 자리는 비워 뒀어. 나머지 설비는 그대로야.
{what:은} 다시 짓지 않고 나머지 설비만 남겼어.
부탁대로 {what} 자리는 건드리지 않았어.
{what:이} 빠져도 나머지 설비까지 철거할 필요는 없겠네.
{what} 없이도 남은 설비를 쓸 수 있겠어.
{what} 없이도 남은 설비를 쓸 수 있을 것 같아. 그 자리는 비워 둘게.
{what} 자리는 비워 둘게. 남은 기계로 해 볼 만하겠어.
#repair.keep.retired
{what:이} 빠진 곳은 남은 설비도 그만 쓰기로 했어.
{what} 없이는 생산을 이어 가기 어려워서 복구를 중단했어.
{what} 자리를 비워 두려고 주변 설비 복구도 그만뒀어.
{what:을} 다시 놓지 않으면 나머지 설비도 쓰기 어렵겠어.
남은 설비만으론 생산이 어려워. {what} 자리는 비워 둘게.
{what:은} 다시 놓지 않았어. 거기서 생산하는 건 그만뒀어.
#me.inspect
공장 점검해 줘
공장 설비를 살펴봐 줘.
공장에 문제 있는지 봐 줘.
어디서 막혔는지 점검해 줘.
공장이 잘 돌아가는지 봐 줄래?
공장에 멈춘 곳 좀 찾아 줘.
#note.inspection.rest
점검할 때 설비 {n}대는 생산한 물건이 쌓여서 멈춰 있었어.
#note.inspection.own
내가 설치한 설비 중엔 {n}대가 멈춰 있었어.
#note.inspection.behind
관련 설비 {n}대도 재료가 모자랐어.
#note.inspection.grid
전력망에 연결돼 있지 않아
#note.inspection.power
필요한 전기의 10%도 못 받아
#note.inspection.slow
필요한 전기의 {n}%만 공급하는 전력망도 있어. 거기선 생산이 느려져.
#note.inspection.waiting
아직 물건이 도착하지 않았어
#note.inspection.limit
지금 내가 손볼 수 있는 설비는 {n}대까지야.
#note.inspection.cargo
가져갈 물건이 모자라거나 내 가방에 자리가 부족해.
#note.inspection.poles
지금 가진 테슬라 타워로는 모자라.
#note.inspection.energy
화물 정거장에 충전된 전기가 없어
#note.inspection.drones
화물 정거장에 화물 드론이 없어
#note.inspection.ships
화물 정거장에 화물선이 없어
#inspect.reporting
공장 점검은 끝났어. 지금 결과를 알려 주는 중이야.
공장을 다 살펴봤어. 결과를 얘기하고 있어.
점검은 끝났고 공장에서 본 걸 정리해서 전하는 중이야.
공장 점검 결과를 하나씩 얘기하는 중이야.
공장은 다 봤어. 아직 점검 결과가 남아 있어.
공장 점검을 마치고 확인한 내용을 전하는 중이야.
#inspect.drop
공장 점검을 끝까지 못 했어.
도중에 공장 점검을 멈췄어.
공장을 다 살펴보지 못하고 점검을 중단했어.
공장 점검은 중간에 끊겼어.
이번 공장 점검은 끝까지 못 했어.
공장 점검을 마무리하지 못했어. 도중에 멈췄거든.
#inspect.start
멈춘 설비가 있는지 볼게.
잠깐 멈춘 설비인지 시간을 두고 확인할게.
이 행성에 있는 공장 설비를 살펴볼게.
공장을 여러 번 살펴서 계속 멈춰 있는 설비를 찾을게.
공장 설비를 하나씩 점검해 볼게.
이 행성 공장을 점검할게. 시간이 조금 걸려.
#inspect.busy
공장 점검을 {n}%쯤 마쳤어.
공장 점검 진행률은 {n}%야.
공장 점검은 아직 안 끝났어. 지금 {n}%야.
공장 점검 중이야. 지금은 {n}%쯤.
설비 점검을 {n}% 마쳤어. 나머지도 살펴볼게.
공장 점검은 {n}% 진행됐어. 아직 결과는 안 나왔어.
#inspect.input
{planet} 쪽 {what} {n}대는 {item:이} 모자라서 멈췄어.
> 위치 표시 [show] = 재료가 부족한 설비 위치를 표시했어.
{planet} 쪽 {what} {n}대에 {item:이} 모자랐어.
{planet} 근처에서 {what} {n}대가 {item:을} 기다리더라.
{item:이} 부족한 곳은 {planet} 쪽 {what} {n}대야.
{planet} 쪽 {what} {n}대에 더 필요한 건 {item:이야}.
{planet} 쪽 {what} {n}대에 {item:을} 더 넣어야겠어.
#inspect.chain
{planet} 쪽 {what} {n}대에 {item:이} 부족해. 다음 기계 {m}대도 멈췄어.
> 위치 표시 [show] = 재료가 모자란 곳을 표시했어.
{planet} 쪽 {what} {n}대가 {item:을} 기다려. 다음 기계 {m}대도 같이 쉬고 있어.
{planet} 쪽 {what} {n}대에 {item:이} 필요해. 다음 기계 {m}대도 재료가 끊겼어.
{planet} 쪽 {what} {n}대에 {item:이} 모자라. 뒤쪽 설비 {m}대도 쉬고 있어.
{planet} 쪽 {what} {n}대가 {item} 부족으로 멈췄어. 다음 기계 {m}대까지 멈췄어.
{planet} 쪽 {what} {n}대에 {item:이} 모자라. 뒤쪽 설비도 {m}대 멈췄어.
{planet} 쪽 {what} {n}대는 {item:이} 안 들어와. 그 뒤로 {m}대가 멈춰 있네.
#inspect.full
{planet} 쪽 {what} {n}대에 {item:이} 가득 쌓였어.
> 위치 표시 [show] = 물건이 가득 찬 설비를 표시했어.
{planet} 쪽 {what} {n}대에서 {item:을} 좀 빼내야겠어.
{item:이} 가득 찬 곳은 {planet} 쪽 {what} {n}대야.
{planet} 쪽 {what} {n}대가 {item:을} 더 쌓아 둘 수 없어.
{planet} 쪽 {what} {n}대는 {item:이} 꽉 차서 멈췄어.
{planet} 쪽 {what} {n}대에 쌓인 {item:을} 옮길 곳이 필요해.
#inspect.power
{planet} 쪽 {what} {n}대는 {tech}.
> 위치 표시 [show] = 전기 공급에 문제가 있는 설비를 표시했어.
> 전기 연결 [link] = 전력망에서 빠진 설비를 연결해 볼게.
{planet} 근처에 멈춘 {what} {n}대가 있어. {tech}.
{planet} 쪽 {what} {n}대는 전기가 문제야. {tech}.
{planet} 쪽 {what} {n}대를 점검했어. {tech}.
{planet} 쪽 {what} {n}대의 전력 공급을 확인했어. {tech}.
{planet} 쪽 {what} {n}대가 멈춘 이유를 봤어. {tech}.
#inspect.vein
{planet} 쪽 {what} {n}대는 채취 범위 안에 자원이 없어.
> 위치 표시 [show] = 채취할 자원이 없는 설비를 표시했어.
{planet} 쪽 {what} {n}대가 멈췄어. 닿는 곳에 자원이 없어.
{planet} 쪽 {what} {n}대가 캘 자원이 없어.
{planet} 쪽 {what} {n}대 근처에 채취할 자원이 안 보여.
{planet} 쪽 {what} {n}대는 지금 자리에서 자원을 못 캐.
{planet} 쪽 {what} {n}대는 자원이 있는 곳으로 옮겨야겠네.
#inspect.fuel
{planet} 쪽 {what} {n}대에 연료가 없어. 전기도 모자라.
> 위치 표시 [show] = 연료 떨어진 곳을 표시했어.
> 연료 보충 [fuel] = 연료가 떨어진 발전기에 연료를 가져갈게.
{planet} 쪽 {what} {n}대에 연료가 떨어졌어. 전력도 부족해.
{planet} 쪽에 전기가 모자라. {what} {n}대에 연료를 보태면 좋겠어.
{planet} 쪽 전기가 부족해. {what} {n}대가 연료를 기다려.
{planet} 쪽 {what} {n}대가 멈췄어. 연료도 없고 전기도 부족해.
{planet} 쪽 {what} {n}대에 연료가 바닥나서 전기 부족이 걱정이네.
#inspect.tower
{planet} 쪽 {what} {n}대가 {item:을} 기다려. {tech}.
> 위치 표시 [show] = 물건을 기다리는 화물 정거장 위치를 표시했어.
> 화물 드론 보충 [drones] = 화물 정거장에 화물 드론을 가져다줄게.
{planet} 쪽 {what} {n}대에 {item:이} 안 와. {tech}.
{planet} 쪽 {what} {n}대에 필요한 건 {item:이야}. {tech}.
{planet} 쪽 {what} {n}대가 {item:을} 못 받고 있어. {tech}.
{planet} 근처 {what} {n}대에 {item:이} 안 들어와. {tech}.
{item:을} 기다리는 곳은 {planet} 쪽 {what} {n}대야. {tech}.
#inspect.lab
{planet} 쪽 {what} {n}대에 {item:이} 모자라.
> 위치 표시 [show] = 큐브 모자란 곳에 표시했어.
{planet} 쪽 {what} {n}대가 연구에 쓸 {item:을} 기다려.
{planet} 쪽 {what} {n}대는 {item:이} 부족해서 연구를 못 해.
{planet} 쪽 {what} {n}대에 연구용 {item:을} 더 넣어야겠어.
{planet} 쪽 {what} {n}대가 연구를 멈췄어. {item:이} 모자라.
{planet} 쪽 {what} {n}대가 연구를 이어 가려면 {item:이} 더 필요해.
#inspect.recipe
{planet} 쪽 {what} {n}대에 제조법이 설정돼 있지 않아.
> 위치 표시 [show] = 만들 게 안 정해진 곳을 표시했어.
{planet} 쪽 {what} {n}대는 뭘 만들지 정해야 해.
{planet} 쪽 {what} {n}대가 멈춰 있어. 제조법이 비어 있더라.
{planet} 쪽 {what} {n}대는 제조법을 정해야 돌아가.
{planet} 쪽 {what} {n}대가 쉬고 있어. 정해 둔 제조법이 없어.
{planet} 쪽 {what} {n}대는 제조법을 고르기 전엔 멈춰 있겠어.
{planet} 쪽 {what} {n}대를 봤는데 제조법 칸이 비어 있네.
#inspect.uncharged
{planet} 쪽 {what} {n}대가 전력망 밖이야. 전기가 없어 화물 드론을 못 보내.
> 위치 표시 [show] = 전력망 밖에 있는 화물 정거장 위치를 표시했어.
{planet} 쪽 {what} {n}대에 전기가 안 들어와. 충전해 둔 전기도 없어.
{planet} 쪽 {what} {n}대에 전력망을 연결해야 해. 화물 드론 띄울 전기가 없어.
{planet} 쪽 {what} {n}대가 전력망 밖이라 충전을 못 해.
{planet} 쪽 {what} {n}대는 전력망 밖이야. 남은 전력도 없어.
{planet} 쪽 {what} {n}대는 전기를 다 썼어. 전력망에도 안 이어져 있어.
#inspect.summary
공장 설비 점검을 마쳤어.
공장은 한 바퀴 살펴봤어.
이번 공장 점검 결과야.
공장 점검은 끝났어.
공장에서 멈춘 설비가 있는지 확인했어.
공장 점검을 마치고 결과를 정리했어.
#inspect.unspoken
공장 점검에서 찾은 문제 중 아직 전하지 못한 게 {n}건이야.
점검한 공장에서 찾은 문제 중 {n}건은 자세히 전하지 못했어.
공장 점검은 끝났어. 따로 설명하지 못한 문제가 {n}건 있어.
공장에서 찾은 문제 중 {n}건은 자세히 알리지 못했네.
공장 점검 결과를 다 전하지 못했어. 아직 {n}건이 남았네.
공장 점검을 마쳤어. 미처 알리지 못한 문제가 {n}건이야.
#inspect.more
공장에서 문제가 발견된 곳이 {n}곳 더 있어.
점검 중에 이상이 보인 곳이 {n}곳 더 있었어.
공장에 아직 얘기 안 한 문제가 {n}건 더 있어.
이번 점검에서 따로 설명하지 못한 곳도 {n}곳 있어.
공장 점검에서 방금 말한 문제 말고도 {n}건을 더 찾았어.
공장 점검에서 이상이 보인 곳 중 {n}곳은 따로 설명하지 않았어.
#inspect.stale
점검 때와 상황이 달라져서 지금은 부탁을 들어주기 어려워.
공장 상태가 달라졌어. 다시 점검해야겠네.
점검 결과대로 진행할 수 없어. 설비를 다시 확인해야 해.
아까 점검한 설비를 다시 봐야 해서 부탁한 일은 못 맡았어.
아까 점검한 곳에 지금은 손댈 수 없어.
이번 요청은 처리하지 못했어. 공장 상태를 다시 확인해야겠네.
#inspect.done
이번 공장 점검은 다 끝냈어.
이번 공장 점검에서 눈에 띈 문제는 여기까지야.
이번에 살펴본 공장 설비는 여기까지야.
점검에서 문제가 보인 곳은 이 정도야.
이번 점검은 끝났어.
공장에서 먼저 살펴볼 곳은 여기까지야.
#inspect.none
공장을 살펴봤는데 따로 손볼 곳은 안 보였어.
네 설비에선 눈에 띄는 문제를 못 찾았어.
네 공장을 점검해 보니 따로 알릴 문제는 없네.
계속 멈춰 있어서 손봐야 할 설비는 못 찾았어.
공장을 세 번 살펴봤는데 별다른 문제가 없었어.
이번 점검에선 눈에 띄는 문제가 없었어.
#inspect.hint
재료가 모자라서 기계 {n}대가 한참 멈춰 있어. 공장을 살펴볼까?
> 공장 점검 [inspect] = 다른 설비도 재료가 모자란지 볼게.
> 나중에 [later] = 응. 공장 점검은 나중에 하자.
재료 기다리는 기계가 {n}대는 돼. 공장 좀 볼까?
> 점검해 줘 [inspect] = 공장에서 어디가 막혔는지 볼게.
> 나중에 [later] = 그럼 점검은 미뤄 둘게.
기계 {n}대가 오 분 넘게 재료를 기다려. 공장을 점검할까?
> 점검해 줘 [inspect] = 바로 공장을 점검해 볼게.
> 나중에 [later] = 그럼 지금은 공장 점검을 미룰게.
재료가 오지 않아 멈춘 기계가 {n}대야. 공장을 점검해 볼까?
> 점검해 줘 [inspect] = 공장에 어떤 재료가 부족한지 확인할게.
> 다음에 [later] = 응. 공장은 다음에 점검하자.
기계 {n}대가 아까부터 재료를 기다려. 다른 설비도 볼까?
> 응 [inspect] = 이 행성 설비를 살펴볼게.
> 아니 [later] = 그래. 다른 설비는 지금 점검하지 않을게.
기계 {n}대가 한참째 재료를 못 받고 있어. 공장 전체를 살펴볼까?
> 공장 점검 [inspect] = 그래. 공장을 훑어볼게.
> 나중에 [later] = 일단 점검은 건너뛸게.
#inspect.gone.one
{planet} 쪽 {what} 한 대가 다시 돌아가기 시작했어.
{planet} 쪽에 멈춰 있던 {what} 한 대가 다시 가동됐어.
{planet} 쪽 {what} 한 대는 이제 멈춰 있지 않아.
{planet} 쪽에 서 있던 {what} 한 대가 다시 일하네.
{planet} 근처에서 쉬던 {what} 한 대가 다시 돌아가더라.
{planet} 쪽 {what} 한 대가 다시 돌아가는 걸 확인했어.
#inspect.gone
{planet} 쪽 {what} {n}대 중 절반 이상이 다시 돌아갔어.
{planet} 쪽에 멈췄던 {what} {n}대 중 적어도 반은 다시 돌아가.
{planet} 쪽에 멎었던 {what} {n}대 중 반 이상이 다시 가동됐어.
{planet} 쪽 {what} {n}대 중 절반 이상은 이제 멈춰 있지 않아.
{planet} 쪽에서 쉬던 {what} {n}대 중 절반 이상이 다시 돌아가는 걸 봤어.
{planet} 쪽에 서 있던 {what} {n}대 중 반 이상은 다시 일하고 있었어.
#wish.away
{planet}. {what:은} 돌아가서 챙길게.
{what} 요청은 받았어. {planet}. 복귀한 뒤에 살펴볼게.
{planet}. {what:은} 돌아간 다음에야 시작할 수 있어.
{what:은} 적어 뒀어. {planet}. 도착하면 살펴볼게.
{planet}. {what:은} 돌아갈 때까지 미뤄 뒀어.
{planet}. {what} 요청은 돌아갈 때까지 미뤄 둘게.
{what} 얘긴 들었어. {planet}. 복귀한 뒤에 볼게.
#wish.back
돌아왔어. 아까 부탁한 {what}부터 할게.
왔어. 이제 {what:을} 챙길게.
복귀했어. 미뤄 둔 {what}부터 시작할게.
우리 공장에 돌아왔어. {what:은} 바로 알아볼게.
나 돌아왔어. 기다리던 {what:을} 이제 시작할게.
복귀했어. 미뤄 뒀던 {what:을} 이제 볼게.
돌아왔으니 맡겨 둔 {what:을} 챙겨 볼게.
#say.away
{what}. 지금은 요청을 처리하기 어려워.
{what}. 요청은 돌아간 뒤에야 받을 수 있어.
{what}. 지금은 요청을 바로 처리할 수 없어.
{what}. 요청을 받으려면 우선 복귀해야 해.
지금은 요청을 처리할 수 없어. {what}.
{what}. 지금은 일을 새로 맡을 수 없어.
{what}. 요청을 바로 받긴 어렵겠어.
#inspect.hydrogen
{planet} 쪽 {what} {n}대가 {item:을} 분당 {tech} 태우고 있어. 내 공장은 {item:이} 모자라.
> 위치 표시 [show] = 수소를 태우는 발전소 한 곳에 표시했어.
{planet} 전기는 남는데 {what} {n}대가 {item:을} 분당 {tech} 태워. 내 공장엔 {item:이} 부족해.
내 공장에 {item:이} 모자라. {planet} 쪽 {what} {n}대가 분당 {tech} 태우는 중이야.
{planet} 쪽 {what} {n}대가 태우는 {item:이} 분당 {tech}야. 전기는 이미 넉넉해.
{planet} 쪽 {what} {n}대가 분당 {tech}씩 {item:을} 태워. 내 쪽엔 {item:이} 부족한데.
내 공장에 부족한 {item:을} {planet} 쪽 {what} {n}대가 분당 {tech}씩 태우네.
#player.night
밤에도 {item:을} 더 놓고 있네.
어두워지니 네가 놓은 {item:이} 눈에 잘 안 띄네.
밤에도 {item} 공사가 한창이네.
네가 {item} 놓는 걸 보니 밤에도 쉴 틈이 없구나.
어두운데도 {item} 자리를 잡았네.
밤에 보니 네 {item:이} 낮이랑은 좀 달라 보여.
네가 밤에 놓은 {item:은} 날 밝으면 더 잘 보이겠다.
방금 네가 지은 {item:은} 밤에 보니 더 커 보이네.
#player.returns.built
다녀왔네. 네가 없는 동안 내가 지은 게 {n}개야.
한참 만이네. 그동안 난 설비 {n}개를 더 놨어.
돌아왔구나. 네가 떠난 뒤로 내 건설 기록이 {n}개 늘었어.
네가 비행하는 동안 난 {n}개 지었어. 벨트 한 칸도 하나로 쳐.
멀리 다녀왔네. 난 그사이 설비 {n}개를 세웠어.
네가 자리 비운 사이에 내가 {n}개나 지었네.
#player.reconnected
전력망에서 빠져 있던 {item:이} 다시 돌아가네.
아까 전기가 안 들어가던 {item:이} 일하기 시작했어.
전력망이 끊겼던 {item} 쪽에서 생산을 시작했네.
전기 안 들어오던 {item:이} 움직이고 있어. 이제 연결됐나 봐.
전에 전기가 안 통하던 {item:이} 돌아가는 걸 봤어.
전력망 밖에 있던 {item:이} 이제 물건을 만들고 있네.
#player.recipe.running
제조법이 비어 있던 {item:이} 돌아가네.
아까 뭘 만들지 안 정해져 있던 {item:이} 생산을 시작했어.
{item} 제조법이 정해졌네. 벌써 돌아가고 있어.
제조법이 없던 {item:이} 이제 일하고 있네.
전에 제조법이 비어 있던 {item:이} 물건을 만들고 있어.
제조법이 비어 있던 {item:을} 다시 봤는데 잘 돌아가네.
#recall.row
아까 네가 {item:을} 일정한 간격으로 놓던 게 생각나네.
네가 아까 놓은 {item} 사이로 벨트 지나갈 자리가 있을까 싶더라.
아까 네가 {item:을} 나란히 놓으니까 간격이 한눈에 보이더라.
{item:을} 아까 네가 놓은 것처럼 지으면 개수 세긴 편하겠어.
네가 아까 {item} 놓던 걸 보니까 간격이 거의 똑같던데.
아까 네가 지은 {item} 몇 대는 자로 잰 것처럼 나란하더라.
#idle.together
네가 짓는 걸 보고 있으면 내가 놓친 게 하나씩 보여.
서로 짓다 보면 언젠간 벨트가 한 자리에서 만나겠네.
너도 나도 꽤 지었네. 처음엔 땅이 넓어 보였는데.
나중엔 누가 뭘 지었는지 공장만 봐선 모르겠어.
네가 지은 데랑 내가 지은 데랑 간격부터 다를 것 같아.
둘이 따로 지어도 전력망 하나로 이어지면 한 공장이지.
공장 지을 때 둘이서 같은 빈터를 보고 있으면 좀 긴장돼.
내가 지은 것까지 합치면 우리 벌써 스무 개는 넘겼어.
네가 설비 짓는 동안 나도 제법 지었네.
둘이 지은 걸 전부 가방에 넣으면 꽤 묵직하겠어.
각자 짓다가 딱 한 칸 비면 그게 제일 신경 쓰여.
나도 공장을 짓지만 네가 짓는 걸 구경하는 게 더 재밌어.
#idle.matrix
큐브 처음 만들 땐 색마다 연구소 자리를 어떻게 나눌지 고민했어.
연구가 빨라지면 큐브 실어 나르는 쪽이 바빠지겠네.
연구소에서 만든 큐브를 다른 연구소에서 쓰는 게 재밌네.
연구소 쌓을 때는 위를 보고, 재료 넣을 때는 밑을 보게 돼.
큐브가 네모라서 다행이야. 둥글었으면 다 굴러갔겠어.
연구 목록 하나 바뀌면 바쁜 공장도 달라지네.
연구소 옆에선 벨트 위에 무슨 색이 비는지부터 보게 돼.
파란색 큐브에 들어가는 구리부터 세면 연구 하나도 싸지 않네.
큐브 만들 땐 한 색만 많아도 연구가 잘 안 풀리더라.
연구소를 높이 쌓으면 그림자도 길어지겠어.
연구소에 들어가는 큐브 색만 봐도 무슨 연구인지 짐작이 갈 때가 있어.
기술 하나 배울 때마다 공장에 둘 물건이 또 늘겠네.
#cube.feed.6003
노란색 큐브가 연구소 쪽 저장고에 벨트로 들어왔어.
노란색 큐브를 나르는 벨트가 연구소 앞까지 닿았어. 첫 물량도 받았고.
연구소에 보낼 노란색 큐브가 벨트를 타고 도착했어.
연구소에서 쓰는 저장고로 노란색 큐브가 들어왔어. 이번엔 벨트로 왔네.
노란색 큐브는 이제 연구소 쪽까지 벨트로 나를 수 있어.
연구소에 쓸 노란색 큐브가 벨트 끝까지 온 걸 봤어.
노란색 큐브가 연구소 쪽에 도착했어. 직접 한 번 덜 날라도 되겠어.
연구소에 쓸 노란색 큐브를 이번엔 내 가방에 안 넣고 보냈어.
#cube.feed.6004
연구소 앞 저장고까지 보라색 큐브가 벨트로 왔어.
보라색 큐브가 연구소 쪽에 도착했어. 벨트를 이은 보람이 있네.
보라색 큐브 운반은 벨트에 맡길 수 있겠어. 연구소 쪽에 들어왔거든.
연구소로 가는 벨트 끝에 보라색 큐브가 보이네.
보라색 큐브가 벨트를 타고 연구소 쪽 저장고에 들어갔어.
보라색 큐브가 연구소에서 쓰는 저장고에 닿았어. 걸어 나를 일이 줄겠네.
연구소 쪽에 벨트로 보낸 보라색 큐브가 도착했네.
연구소에 보라색 큐브를 대는 벨트가 제 몫을 하네.
#cube.feed.6005
연구소에 쓸 초록색 큐브가 벨트로 왔어.
초록색 큐브가 연구소 쪽 저장고까지 벨트를 타고 갔어.
초록색 큐브를 벨트로 보냈어. 연구소 쪽에서 받는 것도 봤어.
초록색 큐브가 벨트를 타고 연구소 쪽에 도착했네.
연구소에서 쓰는 저장고에 초록색 큐브가 들어왔어. 벨트가 제법 빠르네.
초록색 큐브가 연구소로 가는 벨트 끝에 닿았어.
연구소 쪽에 도착한 초록색 큐브는 벨트로 보낸 거야.
초록색 큐브가 벨트로 들어오니 연구소까지 한 번 덜 걸어도 되겠네.
#cube.second
{item} 들어오는 쪽에 벨트를 하나 더 이었어.
연구 재료가 들어갈 길이 하나 늘었어. {item} 실을 거야.
{item:을} 받는 저장고에 벨트를 더 연결했어.
연구용 {item:을} 받는 데 벨트가 둘이 됐어.
연구소에 보낼 {item:은} 두 군데서 받을 수 있게 해 뒀어.
{item} 운반을 한쪽 벨트에만 맡기지 않아도 되겠어.
#reuse.stock
전에 만든 {item:을} 쓸 수 있어서 새 공장은 안 짓기로 했어.
{item:은} 먼저 지은 공장에 있네. 또 지을 필요는 없겠어.
전에 지은 공장에서 {item:을} 받기로 했어. 땅을 좀 아꼈네.
{item:은} 쓰던 설비에서 받아. 같은 걸 또 짓진 않을게.
{item:을} 또 만들려다가 쓰던 공장에서 구했어.
먼저 지은 {item} 공장 덕에 이번엔 설비를 더 놓지 않아도 돼.
{item} 공급은 기존 공장에 맡겼어. 새 공장은 일단 뺐어.
{item:은} 새로 공장을 지을 만큼 모자라지 않네. 쓰던 데서 받을게.
#reuse.end
{item} 나오던 벨트 끝을 새 공장에 이었어.
{item:이} 나오던 곳에 벨트를 더 이어서 쓰게 됐어.
전에 깐 벨트에서 {item:을} 받아 오게 연결했어.
{item:을} 실어 나르던 벨트 끝이 마침 비어서 거기 이었어.
새 공장에 쓸 {item:은} 기존 벨트에서 빼 오게 해 뒀어.
{item} 나오던 벨트를 연장해서 썼어. 처음부터 깔 건 없네.
#reuse.mine
쓰던 채굴기에서 {item:을} 받게 됐어. 새로 안 지어도 되겠네.
{item} 캐던 채굴기를 다시 쓸 수 있게 연결했어.
{item} 광맥에 있던 채굴기를 그대로 썼어.
전에 놓은 채굴기에서 {item} 나갈 길을 다시 냈어.
원래 있던 채굴기에 벨트를 이어서 {item:을} 받게 해 놨어.
{item} 채굴기를 하나 아꼈어. 먼저 세워 둔 걸 다시 쓰거든.
#clean.line
쓰지 않던 {item} 생산 설비를 거뒀어.
내가 전에 지은 {item} 공장 하나를 치웠어.
예전에 {item:을} 만들던 설비를 철거했어.
이제 안 쓰는 {item} 공장 자리를 비웠어.
한동안 쉬던 {item} 생산 설비를 치웠어.
내가 쓰던 {item} 생산 설비를 걷어 내서 자리가 좀 났어.
#clean.workshop
{item:을} 만들던 설비를 걷었어.
쓰지 않는 {item} 생산 설비는 철거했어.
전에 쓰던 {item} 생산 설비를 거뒀어. 자리가 좀 났네.
{item:을} 만들던 설비를 치워서 자리를 비웠어.
내가 쓰던 설비를 정리했어. {item:을} 만들던 곳이야.
{item} 만들던 설비는 이제 안 써서 치웠어.
#clean.belts
다 캔 광맥 쪽에서 벨트 {n}개를 회수했어.
채굴기 걷은 자리에 딸린 벨트를 {n}칸 치웠어.
쓰지 않게 된 채굴기 쪽 벨트를 {n}개 거뒀어.
광맥이 다 떨어진 곳에서 벨트 {n}칸을 걷어 냈어.
다 쓴 광맥에 놓은 벨트를 치웠어. 모두 {n}개야.
채굴기 쪽을 정리하면서 벨트도 {n}개 챙겼어.
#wind.fusion
소형 핵융합 발전소가 전기를 대고 있어서 풍력 발전기 한 대를 거뒀어.
같은 전력망에 소형 핵융합 발전소가 돌아가길래 풍력 발전기 하나를 뺐어.
풍력 발전기 한 대를 치웠어. 소형 핵융합 발전소로 여유가 생겼거든.
소형 핵융합 발전소 덕에 풍력 발전기 한 대를 치울 수 있었어.
소형 핵융합 발전소가 도는 쪽에서 풍력 발전기 하나를 회수했어.
풍력 발전기 하나를 걷었어. 소형 핵융합 발전소가 몫을 나눠 맡고 있어.
#wind.recover
남는 전력을 확인하고 풍력 발전기 한 대를 치웠어.
풍력 발전기를 하나 거둬서 땅이 좀 났어.
전기가 남는 쪽에서 내 풍력 발전기 한 대를 뺐어.
풍력 발전기 하나를 철거했어. 전력망이 끊기지 않을 자리였어.
풍력 발전기 한 대 회수했어. 다른 곳에 쓸 수 있겠네.
전력에 여유가 생겨서 풍력 발전기 한 대를 걷어 왔어.
#remote.diamond
공장 지을 자리가 모자라서 {planet}에 다이아몬드 공장을 세웠어.
다이아몬드 공장은 같은 항성계의 {planet}에 지었어.
{planet}에 다이아몬드 공장을 놓았어. 가까운 데 땅이 없더라.
다이아몬드 공장 자리를 찾다 보니 {planet}까지 가서 지었네.
다이아몬드 만드는 설비를 {planet}에 다 지었어.
우리 행성에 자리가 안 나서 다이아몬드 공장은 {planet}에 세웠어.
#remote.smelter
{planet} 광산 옆에 {item} 만드는 제련기를 놨어.
광석을 캐는 {planet}에서 바로 {item:을} 만들 수 있게 제련기를 지었어.
{item} 만들 제련기는 {planet} 광산 가까이에 세웠어.
{planet} 광산에 {item:을} 만들 제련기를 설치했어.
{planet} 광산에 {item} 제련 설비를 붙여 놨어.
{item:은} 광석부터 실어 나를 필요가 줄겠어. {planet} 광산에 제련기를 놨거든.
#remote.bar
화물 정거장에 들어온 {item:이} {n}개 늘었어.
받는 쪽 화물 정거장에 {item:이} {n}개 더 쌓였어.
화물 정거장 재고를 보니 {item:이} {n}개 늘었네.
화물 정거장에 {item} {n}개가 더 들어왔어.
받는 화물 정거장 쪽 {item} 재고가 {n}개 늘었네.
화물 정거장을 다시 보니 {item:이} {n}개 더 있네.
#warp.first
내 첫 워프 비행이야. 목적지는 {planet:이야}.
처음으로 워프를 써서 {planet} 쪽으로 출발했어.
{planet}까지 가려고 처음 워프를 시작했어.
첫 워프 목적지는 {planet:이야}. 다른 항성계까지 가네.
워프로는 처음 떠나네. {planet} 쪽이야.
{planet}에 가는 길에 처음으로 우주 워퍼를 썼어.
#warp.mine
다른 항성계의 {planet}에서 {item:을} 실어 보낼 준비가 됐어.
{planet}에서 {item:을} 보낼 화물 정거장을 준비했어.
{item:을} 실어 보낼 설비가 다른 항성계의 {planet}에 생겼어.
{planet}에서 {item:을} 보낼 준비를 마쳤어. 꽤 먼 길이네.
이제 {item:은} {planet}에서 항성계 밖으로 보낼 수 있겠어.
{planet}에서 {item:을} 보낼 화물 정거장이 준비됐어. 우주 워퍼도 필요하겠네.
#warp.rare
{item} 받는 화물 정거장에 재고가 늘었어.
성간 화물 정거장을 보니 {item:이} 더 들어왔네.
{item:을} 받는 쪽에 재고가 좀 쌓였어.
성간 화물 정거장에서 {item:이} 늘어난 걸 봤어.
화물 정거장에 {item:이} 더 들어온 모양이야.
멀리서 받는 {item:이} 화물 정거장에 조금 더 쌓였네.
#warp.acid
{planet}에선 바다에서 황산을 퍼 올릴 수 있게 해 뒀어.
황산은 {planet} 바다에서 받으려고 해. 액체 펌프를 놨거든.
{planet}에선 황산을 만들 필요가 없네. 바다에 액체 펌프를 달았어.
황산 퍼 올릴 자리를 찾았어. {planet} 바닷가에 액체 펌프를 놨어.
{planet}의 황산 바다에 액체 펌프를 설치했어.
{planet}에선 화학 정제소 없이도 황산을 보낼 수 있어. 바다에서 퍼 올리거든.
#help.part.power
전력 보강은 일부만 했어. {what}.
발전기 작업 결과를 봤어. {what}.
전력 보강을 다 마치진 못했어. {what}.
전력 문제는 아직 다 해결하지 못했어. {what}.
발전기 쪽 일은 다 못 마쳤어. {what}.
내가 맡은 전력 보강 얘기야. {what}.
#help.wind
전력 보강에 쓸 풍력 발전기를 상자에서 {n}대 꺼냈어.
상자에서 풍력 발전기 {n}대를 꺼냈어. 네 전력망에 쓸 거야.
네 쪽에 지을 풍력 발전기를 챙겼어. 상자에서 {n}대 꺼냈어.
전기가 부족한 곳에 놓으려고 상자에서 풍력 발전기 {n}대를 가져왔어.
상자에서 챙긴 풍력 발전기 {n}대는 전력 보강에 쓸게.
네가 맡긴 일에 쓸 풍력 발전기 {n}대를 상자에서 찾았어.
#help.grid
같은 전력망에 발전기를 짓고 있어서 이전 공사를 이어 갈게.
발전기 짓던 곳이 같은 전력망이네. 한 번에 같이 할게.
네가 말한 전력망에 진행 중인 공사가 있어. 따로 또 시작하진 않을게.
같은 전력망에 발전기 짓는 일은 하나로 합쳤어.
네가 맡긴 전력 보강은 먼저 하던 공사랑 같이 처리할게.
이미 발전기를 짓던 전력망이라 공사를 두 번 할 필요는 없겠네.
#player.build.2001
벨트를 잇는구나. 걸어서 나르는 것보단 훨씬 편하지.
네가 고른 길로 벨트를 깔면 몇 칸이나 나올까 싶네.
벨트 한 칸 값은 싼데 멀리 깔다 보면 얘기가 달라져.
벨트를 놓을 때 난 분류기가 닿을 자리부터 봐.
벨트가 비어 있을 땐 방향을 한 번 더 봐야겠더라.
네가 벨트 까는 걸 보니 나도 가방에 몇 개 남았는지 궁금하네.
#player.build.2002
고속 컨베이어 벨트를 놓는구나. 같은 폭에 더 많이 싣겠네.
고속 컨베이어 벨트도 중간에 느린 벨트가 끼면 거기서 밀리더라.
고속 컨베이어 벨트에 맞추려면 분류기도 바쁘겠네.
고속 컨베이어 벨트는 물건이 듬성듬성 보여도 꽤 많이 날라.
고속 컨베이어 벨트를 골랐네. 전자기 터빈도 좀 들었겠어.
고속 컨베이어 벨트가 꽉 차려면 만들어 내는 양도 꽤 많아야 해.
#player.build.2003
초고속 컨베이어 벨트네. 눈으로 세긴 어렵겠다.
초고속 컨베이어 벨트라면 먼 데서도 금방 오겠어.
초고속 컨베이어 벨트로 보내도 받는 쪽이 느리면 쌓이더라.
초고속 컨베이어 벨트가 쉴 틈 없이 돌면 볼만하겠네.
초고속 컨베이어 벨트 한 칸만 느린 걸로 바꿔도 바로 티가 날 거야.
초고속 컨베이어 벨트를 쓰면 같은 땅에 더 많이 실어 나를 수 있겠어.
#player.build.2011
분류기네. 가까이서 옮길수록 손이 빨라.
분류기는 화살표 하나 뒤집히면 영 다른 일을 하더라.
분류기를 놓을 때는 양쪽에 뭐가 있는지부터 보게 돼.
분류기 하나 놓으려다 벨트를 통째로 옮긴 적도 있어.
분류기 팔이 짧게 오갈 자리가 제일 편해.
분류기 필터를 쓰면 섞여 와도 골라낼 수 있어.
#player.build.2012
고속 분류기를 쓸 자리네. 옮길 게 많은가 봐.
고속 분류기는 멀리 뻗어도 가까울 때만큼 빠르진 않아.
고속 분류기로 바꾸면 기계가 덜 기다릴 수도 있어.
고속 분류기도 전기가 부족하면 느려지더라.
고속 분류기 필터를 쓰면 필요한 재료만 골라 넣을 수 있어.
고속 분류기는 같은 물건을 많이 넣을 때 편하겠네.
#player.build.2013
초고속 분류기면 팔이 바쁘게 움직이겠어.
초고속 분류기를 쓰는구나. 전기도 같이 봐야겠네.
초고속 분류기도 가까이 놓으면 더 많이 나를 수 있어.
초고속 분류기네. 재료 넣는 속도는 꽤 나오겠어.
초고속 분류기로 빼내도 벨트가 꽉 차면 기다려야 해.
초고속 분류기 앞에선 물건이 지나가자마자 사라질 때가 있어.
#player.build.2014
스택 분류기네. 한꺼번에 여러 개씩 나르겠어.
스택 분류기 하나면 분류기 놓을 자리를 좀 아끼겠네.
스택 분류기는 물건을 겹쳐서 내보낼 수 있지.
스택 분류기가 집어 갈 만큼 물건이 쌓이면 볼만하겠다.
스택 분류기까지 쓰면 벨트 한 칸에 실릴 양도 달라져.
스택 분류기 놓는구나. 팔이 몇 개는 줄어들겠네.
#player.build.2020
분배기 놓을 자리구나. 네 방향을 다 쓰려면 꽤 넓어야겠어.
분배기 옆에 벨트 휘어 들어갈 자리도 있으면 편해.
분배기에서 먼저 보낼 쪽을 정해 두면 덜 헷갈려.
분배기는 벨트가 한곳에 모이는 데 쓰기 좋지.
분배기 하나로 들어오는 길이랑 나가는 길을 나눌 수 있겠네.
분배기에서 물건을 골라 내보내면 벨트가 한결 단순해져.
#player.build.2040
자동 중첩기를 놓는구나. 물건을 포개서 싣겠네.
자동 중첩기를 쓰면 벨트 한 칸에 더 실을 수 있겠어.
자동 중첩기 앞뒤를 보면 물건 사이에 빈칸이 달라지겠네.
벨트를 더 깔 땅이 없을 땐 자동 중첩기도 방법이야.
자동 중첩기는 같은 물건이 붙어서 올 때 쓸 만하겠어.
자동 중첩기로 포갠 다음에 빈칸을 다시 채우면 더 많이 가겠네.
#player.build.2030
트래픽 모니터를 놓는구나. 이제 직접 셀 일은 줄겠네.
트래픽 모니터로 얼마나 지나가는지 재 볼 자리네.
트래픽 모니터는 공장이 멈추기 전에 알아채는 데도 좋지.
벨트가 비는 시간이 길면 트래픽 모니터로 보이겠어.
트래픽 모니터가 있으면 눈으로 빠르기만 보는 것보다 정확하겠네.
트래픽 모니터로 잰 양이랑 공장에서 쓴 양이 다를 때도 있어.
#player.build.2313
스프레이 분사기구나. 가속제 들어갈 길도 필요하겠네.
스프레이 분사기를 놓으면 가속제가 얼마나 빨리 닳는지 보게 돼.
스프레이 분사기는 재료가 모이는 길목에 두면 편해.
스프레이 분사기를 지나도 가속제가 비었으면 그대로 가더라.
가속제 실은 벨트가 스프레이 분사기 위로 지나갈 자리네.
스프레이 분사기 뒤에 가속제 묻은 재료가 오면 전력도 더 들겠어.
#player.build.2107
물류 센터를 놓는구나. 물류 봇이 오갈 자리네.
물류 센터에 물류 봇이 있으면 가방까지 배달받을 수 있어.
물류 센터는 저장고 위에 얹으니 땅을 덜 먹네.
물류 센터가 쓰는 물류 봇은 화물 드론보다 작더라.
물류 센터가 가까우면 물건 받는 데 덜 기다리겠어.
물류 센터를 쓰면 사소한 부품 때문에 걸어갈 일이 줄어.
#player.build.2101
소형 저장고네. 벨트 끝에서 남는 걸 모으기 좋지.
소형 저장고도 몇 개 쌓으면 꽤 들어가겠어.
소형 저장고를 보니 내 가방도 좀 비우고 싶네.
소형 저장고는 한도를 두면 재료가 너무 많이 쌓이지 않아.
소형 저장고 안에 뭐가 차는지 보면 남아도는 게 보여.
소형 저장고 하나가 기계 사이에서 시간을 벌어 주기도 해.
#player.build.2102
대형 저장고를 놓는구나. 꽉 채우면 꺼내는 것도 일이겠어.
대형 저장고네. 생산이 한동안 끊겨도 버틸 수 있겠어.
대형 저장고까지 가득 차면 쓰는 데가 얼마나 되는지 봐야겠네.
대형 저장고엔 물건이 한번 쌓이면 빠지는 데도 한참 걸려.
대형 저장고를 끝까지 채우려면 물건이 제법 들겠어.
대형 저장고를 쌓으면 옆으로는 땅을 덜 차지하겠네.
#player.build.2106
저장 탱크네. 액체랑 기체 보관하기 좋지.
저장 탱크는 높이 쌓으면 땅을 좀 아낄 수 있어.
저장 탱크까지 다 차면 앞쪽 공장이 멈출 수도 있어.
저장 탱크는 열어 보지 않아도 얼마나 찼는지 보여서 좋아.
저장 탱크 하나 채우려면 꽤 오래 걸리겠네.
저장 탱크에 모아 두면 한동안 공급이 끊겨도 버틸 수 있겠어.
#player.build.2303
조립기를 놓는구나. 재료 가짓수만큼 길이 필요하겠네.
조립기 옆에 분류기 뻗을 자리가 있으면 편하지.
조립기에서 물건이 나오는 쪽은 나중에 모으기 쉬운 데가 좋아.
조립기 하나가 맡을 일을 정하면 벨트 놓을 자리도 보이겠어.
조립기는 제조법 바꾸면 예전 재료가 남을 때가 있더라.
조립기 주위에 빈칸을 좀 두면 나중에 재료를 더 대기 편해.
#player.build.2304
조립기 MK.II를 놓는구나. 재료가 좀 더 빨리 닳겠어.
조립기 MK.II는 제조법에 적힌 시간대로 계산하기 편해.
조립기 MK.II네. 먹는 전기도 눈여겨봐야겠다.
조립기 MK.II에 맞춰서 물건 빼는 속도도 봐야겠네.
조립기 MK.II라면 느린 조립기보다 적게 놓아도 되겠어.
조립기 MK.II가 바쁘게 돌려면 재료도 꾸준히 와야겠네.
#player.build.2305
조립기 MK.III이네. 재료 대는 쪽이 바빠지겠어.
조립기 MK.III은 전기도 많이 쓰니 발전기 생각부터 나.
조립기 MK.III을 쓰면 기계 놓을 땅이 좀 덜 들겠네.
조립기 MK.III을 만들 때 양자 칩까지 들어가는 게 늘 아까워.
조립기 MK.III은 빨라서 물건 나갈 길도 넉넉해야 해.
조립기 MK.III에 느린 분류기를 달면 기계가 기다릴 수도 있어.
#player.build.2201
테슬라 타워를 놓는구나. 전기가 닿을 데가 늘겠네.
테슬라 타워는 다음 타워까지 닿는지부터 보게 돼.
테슬라 타워 하나 차이로 전력망이 둘로 갈리기도 하더라.
테슬라 타워 자리를 먼저 잡으면 전력망 잇기가 편해.
테슬라 타워 근처에 분류기까지 들어오면 딱 좋겠네.
테슬라 타워는 나중에 벨트 깔 길에서 한 칸 비켜 두면 편하지.
#player.build.2202
무선 동력 타워네. 네 메카가 충전할 자리구나.
무선 동력 타워 옆에 네가 서 있으면 전기가 더 들겠어.
무선 동력 타워를 놓는구나. 네 메카 충전할 때 쓰기 좋지.
무선 동력 타워가 있으면 네가 연료를 좀 아낄 수 있겠네.
네 메카를 충전하려면 무선 동력 타워에도 전기가 들어와야 해.
무선 동력 타워 근처는 네가 잠깐 쉬어 가기 좋겠네.
#player.build.2212
위성 변전소를 놓네. 전기가 꽤 넓게 닿겠어.
위성 변전소는 건물이 빽빽한 곳에서 쓰기 좋아.
위성 변전소 하나면 테슬라 타워를 여러 개 세울 자리를 아끼겠네.
위성 변전소네. 넓게 전기를 댈 생각인가 봐.
위성 변전소는 키가 커서 멀리서도 위치가 잘 보이더라.
위성 변전소가 닿는 데까지 공장을 넓히면 제법 크겠네.
#player.build.2203
풍력 발전기네. 연료 나를 걱정은 없겠어.
풍력 발전기를 놓을 땐 옆 발전기와 간격부터 보게 돼.
풍력 발전기는 광산처럼 떨어진 데 쓰기 편하지.
풍력 발전기를 놓는구나. 행성마다 바람이 달라서 출력도 달라.
풍력 발전기 사이 빈 땅에도 생각보다 많은 게 들어가더라.
풍력 발전기는 밤에도 바람만 있으면 돌아가니 좋아.
#player.build.2204
화력 발전기네. 연료를 어떻게 댈지가 문제겠어.
화력 발전기 옆에 연료 들어갈 길도 있어야겠네.
화력 발전기는 전기가 모자랄 때 연료 넣는 분류기도 느려져.
화력 발전기라면 연료를 조금 모아 놓는 게 마음 편하더라.
화력 발전기에 뭘 태우느냐에 따라 연료 닳는 속도가 달라.
화력 발전기는 연료가 제때 들어오는지가 제일 신경 쓰여.
#player.build.2211
소형 핵융합 발전소를 놓는구나. 중수소 연료봉 쓸 데가 생기네.
소형 핵융합 발전소는 연료봉 하나가 꽤 오래가.
소형 핵융합 발전소라면 풍력 발전기 놓을 땅을 아끼겠어.
소형 핵융합 발전소 근처엔 중수소 연료봉을 좀 쌓아 두면 좋지.
소형 핵융합 발전소는 연료가 끊길 때 전력이 크게 줄어.
소형 핵융합 발전소네. 연료봉 넣을 분류기도 전기가 필요해.
#player.build.2213
지열 발전기를 놓는구나. 뜨거운 땅도 쓸모가 있네.
지열 발전기는 자리 조금만 옮겨도 출력이 달라지더라.
지열 발전기네. 연료를 따로 나를 필요가 없겠어.
지열 발전기 놓을 땅은 토대로 덮기 아깝지.
지열 발전기는 밤이 와도 멈출 걱정이 없겠네.
지열 발전기는 땅을 잘 고르면 오래 두고 쓰기 좋겠어.
#player.build.2301
채굴기를 놓는구나. 한 번에 닿는 광맥이 많을수록 빨라.
채굴기는 조금만 돌려도 닿는 광맥 수가 달라져.
채굴기 여럿이 같은 광맥을 캐면 금방 바닥이 보이겠네.
채굴기에서 나온 광석 실을 벨트도 꽤 바빠지겠다.
채굴기를 놓을 땐 광맥에 눈이 가서 전기를 깜빡하기 쉽더라.
채굴기는 광석이 나오는 쪽에 다른 채굴기가 끼지 않게 둬야 편해.
#player.build.2316
고급 채굴기를 놓는구나. 화물 드론으로도 실어 올 수 있겠네.
고급 채굴기는 속도를 높이면 전력도 많이 쓰더라.
고급 채굴기 하나가 맡는 광맥이 제법 많겠어.
고급 채굴기는 광석을 받을 쪽에 화물 드론이 있으면 편해.
고급 채굴기는 벨트를 여러 개 뺄 수 있어서 길 잡기가 편하지.
고급 채굴기를 보니 광맥보다 전력망을 먼저 보게 되네.
#player.build.2306
액체 펌프 자리네. 물가에 땅을 남겨 둘 만해.
액체 펌프에서 나오는 것도 벨트로 나르니까 편해.
액체 펌프는 물가 모양에 따라 놓기 까다로울 때가 있어.
액체 펌프에서 바로 저장 탱크로 보내면 남는 양을 보기 쉽겠네.
액체 펌프 놓을 때는 바다에 뭐가 들었는지부터 봐야 해.
액체 펌프가 물가에 있으니까 전기도 거기까지 와야겠네.
#player.build.2302
제련기네. 캐는 곳 가까이에 두면 나르기 편하지.
제련기는 불이 들어와야 일하는 티가 나더라.
제련기를 놓는구나. 광석 들어갈 길이랑 제품 나갈 길이 필요해.
제련기 옆엔 분류기가 짧게 오갈 자리가 좋겠어.
제련기는 제조법마다 굽는 시간이 조금씩 달라.
제련기 한 대만 놓아도 풍력 발전기 하나로는 모자랄 때가 있어.
#player.build.2315
차원 제련기네. 광석이 꽤 빨리 줄어들겠어.
차원 제련기는 제련기보다 적게 놓아도 같은 양을 구울 수 있어.
차원 제련기는 손이 빨라서 분류기가 못 따라가기도 해.
차원 제련기까지 쓰면 전력도 넉넉해야겠네.
차원 제련기를 놓을 만큼 귀한 재료를 모았나 보네.
차원 제련기를 쓰면 땅이 좁은 곳에서 좀 낫겠어.
#player.build.2307
원유 추출기구나. 원유 정제소까지 길도 필요하겠네.
원유 추출기는 오래 쓰면 나오는 양이 줄 수도 있어.
원유 추출기 옆에 저장 탱크를 두면 정제소가 쉬어도 모아 둘 수 있어.
원유 추출기를 놓을 땐 유전마다 나오는 양부터 보게 돼.
원유 추출기네. 벨트 한쪽으로 원유가 나올 자리구나.
원유 추출기는 유전에 맞춰 놔야 해서 길을 돌아갈 때가 많아.
#player.build.2308
원유 정제소를 놓는구나. 수소랑 정제유 나갈 길이 따로 있으면 좋지.
원유 정제소는 한쪽만 꽉 차도 멈춰서 손이 가.
원유 정제소에서 수소가 남으면 저장 탱크가 금방 차더라.
원유 정제소는 제조법에 따라 드나드는 물건이 꽤 달라져.
원유 정제소 옆에 분류기 필터를 잘못 맞추면 골치 아프더라.
원유 정제소네. 원유를 얼마나 댈 수 있는지 궁금해졌어.
#player.build.2309
화학 정제소는 유난히 재료 들어갈 길이 많아.
화학 정제소를 놓는구나. 물이 필요한 제조법도 있지.
화학 정제소에 들어오는 재료는 액체가 많아서 저장 탱크가 쓸 만해.
화학 정제소에서 황산을 만들 거면 돌도 필요해.
화학 정제소 옆에 원료가 모이면 공장 모양이 복잡해져.
화학 정제소 자리를 잡았네. 제조법에 따라 벨트가 여러 개 필요하겠어.
#player.build.2317
양자 화학 정제소네. 재료 들어오는 속도가 중요하겠어.
양자 화학 정제소까지 쓰면 같은 땅에서 더 많이 만들 수 있겠네.
양자 화학 정제소는 전기도 더 드니 발전기부터 생각나.
양자 화학 정제소를 놓는구나. 재료가 꽤 빨리 닳겠어.
양자 화학 정제소는 일하는 속도에 맞춰서 제품도 빨리 빼야겠네.
양자 화학 정제소라면 설비 숫자를 좀 줄일 수 있겠어.
#player.build.2314
분별기를 놓는구나. 수소가 다시 돌아올 길이 있으면 좋아.
분별기에 수소를 계속 돌리면 중수소가 조금씩 나오지.
분별기는 수소가 많이 지나갈수록 바빠져.
분별기 쪽은 벨트가 끊김 없이 돌아야 마음이 놓여.
분별기는 지나간 수소를 다시 받는 데서 길이 꼬이기 쉽더라.
분별기에서 중수소만 빠져나가면 수소를 그만큼 더 채워야겠어.
#player.build.2205
태양 전지 패널을 놓는구나. 밤에 쓸 전기도 생각해야겠네.
태양 전지 패널은 햇빛 드는 시간이 긴 데가 좋아.
태양 전지 패널을 멀리 나눠 놓으면 해 지는 시간도 달라져.
태양 전지 패널에 쓸 고순도 규소를 모으는 게 일이더라.
태양 전지 패널로 낮에 남은 전기를 모아 두면 밤에 쓸 수 있겠어.
태양 전지 패널을 놓을 때는 행성마다 햇빛이 얼마나 센지도 보게 돼.
#player.build.2206
축전지를 놓는구나. 남는 전기가 갈 곳이 생기겠네.
축전지는 전기가 남을 때 미리 채워 둬야 쓸 만하지.
축전지 하나가 전력이 모자란 순간에 시간을 좀 벌어 주겠어.
축전지가 자꾸 비면 발전량이 부족한 걸지도 몰라.
축전지는 다 차고 나면 전기가 남아도 더 못 담아.
축전지가 있으면 밤에 태양광이 줄어도 잠깐은 버티겠네.
#player.build.2209
에너지 교환기네. 축전지 나르는 길도 잡아야겠어.
에너지 교환기는 충전할 때랑 방전할 때 드나드는 게 반대야.
에너지 교환기에서 나온 빈 축전지도 다시 쓸 수 있지.
에너지 교환기로 전기를 옮기면 연료 대신 축전지가 오가겠네.
에너지 교환기 앞에서 축전지가 밀리면 전기도 제때 못 보내더라.
에너지 교환기를 놓는구나. 전기도 짐처럼 실어 나를 수 있겠어.
#player.build.2210
인공 태양을 놓는구나. 이름에 비해 땅은 조금 쓰네.
인공 태양은 밤낮 가리지 않고 발전할 수 있지.
인공 태양 하나에 전기를 많이 맡기면 연료가 끊길 때가 걱정이야.
인공 태양까지 왔네. 연료봉 모아 둘 자리가 있으면 좋겠어.
인공 태양은 연료봉 하나에 들어가는 재료부터 만만치 않더라.
인공 태양을 보니 이제 땅 위에도 해가 뜨겠네.
#player.build.2208
광선 수신기를 놓는구나. 하늘이 오래 보일 자리면 좋겠어.
광선 수신기는 오래 이어서 받을수록 효율이 좋아져.
광선 수신기를 많이 세워도 위에서 보내는 양에 한계가 있어.
광선 수신기 옆에는 중력 렌즈 들일 자리도 있으면 편하더라.
광선 수신기는 행성이 도는 동안 얼마나 오래 받는지가 궁금해.
광선 수신기를 보면 스피어 쪽 전력부터 확인하게 돼.
#player.build.2311
전자기 레일 이젝터네. 솔라세일 공급할 길이 필요하겠다.
전자기 레일 이젝터는 궤도가 보여야 쏠 수 있지.
전자기 레일 이젝터가 쉬면 발사 각도부터 보게 돼.
전자기 레일 이젝터를 놓는구나. 어느 궤도에 쏠지 궁금하네.
전자기 레일 이젝터는 솔라세일이 넉넉해도 각도가 안 나오면 쉬더라.
전자기 레일 이젝터를 세우려니 하늘에 눈이 가네.
#player.build.2312
수직 발사대를 놓는구나. 소형 운반 로켓이 필요하겠네.
수직 발사대는 한 번 쏘고 나면 다시 채울 시간이 들지.
수직 발사대까지 로켓을 실어 나르려면 벨트도 한몫하겠어.
수직 발사대 옆에 로켓을 모아 놓으면 한동안 쉬지 않고 쏘겠네.
수직 발사대가 바쁘려면 로켓 공장이 더 바빠지겠어.
수직 발사대를 보니 스피어 설계를 얼마나 채웠는지 궁금하네.
#player.build.2310
소형 입자 충돌기를 놓는구나. 전기가 꽤 필요하겠어.
소형 입자 충돌기는 이름에 비해 자리가 많이 들지.
소형 입자 충돌기로 중수소를 만들려면 수소가 많이 들어가.
소형 입자 충돌기는 켜고 나서 전력 공급률부터 보게 돼.
소형 입자 충돌기네. 벨트가 드나들 방향부터 잡아야겠어.
소형 입자 충돌기에서 나오는 물건은 제조법에 따라 둘이 되기도 해.
#player.build.2103
행성 내 화물 정거장에 화물 드론이 드나들겠네.
행성 내 화물 정거장으로는 같은 행성 안에서 짐을 나를 수 있어.
행성 내 화물 정거장을 놓는구나. 벨트를 길게 깔 일이 줄겠어.
행성 내 화물 정거장은 충전할 때 전기를 제법 써.
행성 내 화물 정거장에 물건을 받을 땐 보낼 쪽도 맞춰야 해.
행성 내 화물 정거장 앞에 벨트 뺄 자리가 넓으면 편하지.
#player.build.2104
성간 화물 정거장 자리구나. 이제 행성 사이에 길을 낼 수 있겠어.
성간 화물 정거장은 화물선이랑 화물 드론을 같이 쓸 수 있지.
성간 화물 정거장을 놓는구나. 충전할 때 전기가 많이 들어.
성간 화물 정거장은 같은 행성 안에서 쓸 몫도 따로 정할 수 있어.
성간 화물 정거장에 우주 워퍼를 보낼 길도 있으면 나중에 편해.
성간 화물 정거장 앞은 들어오고 나가는 벨트로 복잡해지기 쉽더라.
#player.build.2105
궤도 수집기는 화물선이 가지러 와야 짐이 빠져.
궤도 수집기를 놓을 자리는 적도를 따라 이어지겠네.
궤도 수집기에선 모은 기체 일부를 직접 쓰지.
궤도 수집기라면 받을 행성에 화물선이 필요하겠어.
궤도 수집기는 땅에 전력망을 이을 일이 없어 편해.
궤도 수집기를 보니 가스 행성에도 일할 데가 제법 많네.
#player.build.2901
매트릭스 연구소네. 위로 더 쌓을 자리도 있겠어.
매트릭스 연구소엔 큐브가 들어가기도 하고 나오기도 하지.
매트릭스 연구소를 쌓으면 밑에 재료 넣는 쪽이 바빠져.
매트릭스 연구소는 연구마다 필요한 색이 달라서 벨트가 여럿 필요해.
매트릭스 연구소에 빈 색깔 하나 때문에 연구가 멈추기도 하더라.
매트릭스 연구소를 높이 쌓으면 옆에 다른 공장 지을 땅이 남아.
#visit.bag
내 설비에 있던 {item:은} {n}개 줄고 네 가방엔 그만큼 늘었네.
네 가방에 {item:이} {n}개 늘었어. 내 쪽에서 줄어든 만큼이네.
네가 내 설비를 연 사이에 가방에 {item:이} {n}개 더 생겼네.
내 설비에선 {item:이} 줄었는데 네 가방엔 딱 {n}개 늘었네.
네 가방에 늘어난 {item:이} 내 설비에서 줄어든 만큼이야. {n}개네.
내 쪽에서 {item:이} {n}개 빠졌어. 네 가방엔 그만큼 들어왔고.
#visit.deposit
내 설비에 {item:이} {n}개 늘었네. 네 가방에서 줄어든 만큼이야.
네 가방에선 {item:이} {n}개 줄고 내 설비엔 그만큼 더 있네.
내 설비를 열어 본 사이에 {item:이} {n}개 늘었어. 가방에선 그만큼 줄었네.
{item:이} 내 쪽에 {n}개 더 생기고 네 가방에선 그만큼 빠졌어.
네 가방에서 줄어든 만큼 내 설비에 {item:이} 늘었어. {n}개야.
내 쪽에 늘어난 {item:은} {n}개야. 네 가방에선 딱 그만큼 줄었네.
#idle.early
전기만 들어와도 손으로 할 일이 꽤 줄어.
처음엔 철을 어디에 먼저 쓸지 정하는 게 어렵더라.
전기를 잇다 보면 테슬라 타워가 금방 동나.
처음에 모아 둔 구리는 회로 기판 만들 때 금방 사라져.
처음엔 광맥이랑 공장 사이를 짧게 잡는 게 편해.
첫 제련기 옆에 다음 제련기 놓을 땅까지 비워 두면 좋더라.
파란색 큐브 만들기 시작하면 구리도 금방 닳겠어.
처음에 쓰는 벨트는 꼭 몇 칸씩 모자라.
공장 처음 세울 땐 발전기 하나도 크게 느껴져.
맨 처음 놓은 발전기는 나중에 어디 있는지도 모르겠더라.
#idle.matrix.2
파란색 큐브 하나엔 자기 코일이랑 회로 기판이 하나씩 들어가.
파란색 큐브 만드는 데 구리가 두 군데나 들어가네.
파란색 큐브에 들어가는 자석은 철 주괴 대신 철 광석부터 구워야 해.
파란색 큐브를 만들다 보면 모아 둔 회로 기판이 금방 사라져.
연구소가 파랗게 빛나는 건 멀리서도 알아보겠어.
파란색 큐브 재료는 둘 다 조립기에서 나와.
자기 코일은 발전기에도 파란색 큐브에도 들어가니 바쁘네.
파란색 큐브를 만드는 연구소랑 쓰는 연구소가 나란히 있으면 보기 좋아.
#idle.matrix.3
빨간색 큐브에 수소만 들어갔으면 활성 흑연이 꽤 남았겠네.
빨간색 큐브를 만들 땐 수소보다 정제유가 남는 게 더 신경 쓰여.
빨간색 큐브 하나에 수소도 둘, 활성 흑연도 둘이야.
빨간색 큐브에서 제일 멀리 온 재료는 원유일 때가 많아.
연구소에 빨간색이 비면 수소가 어디서 끊겼는지부터 보게 돼.
빨간색 큐브 만드는 동안 활성 흑연을 연료로 쓰려니 좀 아깝더라.
파란색이랑 빨간색 큐브가 같이 들어오면 연구소가 제법 화려해.
빨간색 큐브만 보면 정제유가 얼마나 쌓였는지 궁금해져.
#idle.matrix.4
노란색 큐브 한 개에 다이아몬드가 하나씩 들어가네.
노란색 큐브에 드는 티타늄은 광석일 때가 더 무겁게 느껴져.
티타늄 결정에 유기 결정까지 들어가니 노란색 큐브는 손이 많이 가.
노란색 큐브 만들 때 다이아몬드를 전부 써 버리면 다른 데 쓸 게 없더라.
노란색 큐브가 비면 티타늄 주괴부터 세게 돼.
노란색 큐브 안엔 결정만 두 종류네. 다이아몬드랑 티타늄 결정.
노란색 큐브가 한참 쌓이면 다이아몬드가 몇 개나 들었을지부터 생각나.
티타늄을 한 번에 많이 실어 오면 노란색 큐브 걱정도 좀 줄어.
#idle.matrix.5
보라색 큐브에 들어간 프로세서만 모아도 제법 되겠어.
보라색 큐브 재료를 거슬러 올라가면 규소가 자꾸 보여.
입자 광대역을 만들 때 플라스틱도 쓰니 보라색 큐브까지 원유가 따라오네.
보라색 큐브에 쓸 입자 광대역을 만들려면 탄소 나노튜브도 있어야 해.
프로세서 만들 때 쓰는 미정질 부품은 보라색 큐브에도 꼭 필요해.
보라색 큐브를 많이 만들면 화물선에 쓸 프로세서도 따로 챙겨야겠어.
보라색 큐브가 비면 프로세서랑 입자 광대역 중 어느 쪽이 먼저 떨어졌는지 봐야 해.
연구소에 보라색이 보이니까 공장에 쌓인 부품들이 한꺼번에 생각나네.
#idle.matrix.6
초록색 큐브를 우주 워퍼로 바꾸면 한 개가 여덟 개로 늘어.
초록색 큐브에 쓸 양자 칩 하나가 나오기까지 공장을 몇 개나 거치는지 모르겠네.
초록색 큐브를 볼 때마다 연구에 쓸지 워프에 쓸지 고민돼.
중력 렌즈는 광선 수신기에도 초록색 큐브에도 쓸 수 있지.
초록색 큐브는 재료가 둘인데 그 둘을 만드는 게 일이야.
초록색 큐브에 들어가는 차원 필터는 만드는 데 유난히 오래 걸리더라.
초록색 큐브가 모이면 다른 항성계가 좀 가까워진 느낌이야.
초록색 큐브까지 오니까 연구소 옆에 벨트 놓을 자리를 더 남겨 둘 걸 그랬어.
#idle.stellar
성간 화물 정거장이 있으면 다른 행성에서 광석을 받을 수 있지.
성간 화물 정거장에 화물선 한 대만 있어도 내가 나를 짐이 꽤 줄어.
화물선은 먼 길을 갈수록 출발할 때 전기를 많이 쓰더라.
성간 화물 정거장에 짐이 많아도 화물선 한 대에 실을 양은 한정돼 있어.
성간 화물 정거장 충전이 끝나면 전력망도 한숨 돌리겠네.
성간 화물 정거장은 높아서 공장 너머에서도 잘 보이더라.
화물선이 한꺼번에 떠나면 충전하는 데도 시간이 들겠어.
화물선 한 대가 오는 동안 공장에선 재료를 얼마나 쓸까 가끔 생각해.
성간 화물 정거장끼리 거리가 멀면 미리 쌓아 둘 재료도 늘어.
화물 드론이랑 화물선이 같이 드나드는 걸 보면 크기 차이가 실감 나.
#idle.launch
로켓을 만들다 보면 하늘보다 발밑 공장을 더 많이 보게 돼.
스피어를 멀리서 보면 뼈대가 먼저 눈에 들어오더라.
로켓 하나에 들어갈 양자 칩을 만들려면 그 앞에 할 일이 많아.
소형 운반 로켓이라고 해도 재료는 조금도 작지 않네.
스피어의 빈칸을 채우는 데 솔라세일이 얼마나 들지 궁금해.
스피어 뼈대는 로켓이 나르고 그 사이는 솔라세일이 채우지.
로켓 발사할 땐 한 대씩 보다가 나중엔 분당 몇 대인지 보게 돼.
스피어에 붙은 솔라세일은 혼자 돌 때랑 달리 수명이 다할 걱정이 없어.
스피어 설계를 크게 잡으면 지상 공장부터 커져야 해.
우주까지 가는 마지막 길보다 로켓 부품 나르는 길이 더 복잡해.";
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
        private const string Actions=" give later come follow along home work rest trade goal tech pick sphere keep restore link fuel drones power build mark quiet inspect show ";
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
            // Each finding has the same location button and optional targeted favour in every wording.
            foreach(string cause in new[]{"input","chain","full","power","vein","fuel","hydrogen","tower","lab","recipe","uncharged"})
            {
                var lines=groups["inspect."+cause];
                for(int i=1;i<lines.Count;i++) replies[lines[i]]=Answers(lines[0]);
            }
            // Scope every give button here to the station setting, never to inventory transfer.
            foreach(string line in groups["hint.drain"])
            {
                var pair=Answers(line);
                if(pair==null) { issues.AppendLine("missing drain replies "+line); continue; }
                foreach(var reply in pair) if(reply.Action=="give") reply.Action="share";
            }
            foreach(var p in groups) if(p.Value.Count==0) issues.AppendLine("empty cue "+p.Key);
            errors=issues.ToString();
        }
        internal static string Check() { return errors; }
        internal static string InspectionNote(string name,int count)
        {
            return Format(groups["note.inspection."+name][0],new Values { N=count });
        }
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
            if(c=='I' && i==word.Length-1)
            {
                if(word.EndsWith("MK.I",StringComparison.OrdinalIgnoreCase)) last=8;
                if(word.EndsWith("MK.III",StringComparison.OrdinalIgnoreCase)) last=1;
            }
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
        // Match complete task phrases before a shorter pattern can mistake part of the task for an item.
        private static readonly string[,] detailedActions={
            { "궤도 채집기용 축전지 충전 중", "궤도 수집기용 축전지를 충전하고 있어" },
            { "궤도 채집기용 축전지 회수 중", "궤도 수집기에 쓸 축전지를 거두고 있어" },
            { "궤도 채집기용 축전지", "궤도 수집기에 쓸 축전지를 준비하고 있어" },
            { "궤도 채집기 자재", "궤도 수집기 부품을 챙기고 있어" },
            { "빠진 설비 복구 대기", "빠진 설비를 다시 놓을 때를 기다리고 있어" },
            { "빠진 설비 복구", "빠진 설비를 복구하고 있어" },
            { "물품을 건네러 걸어", "물건 건네러 네 쪽으로 걸어가고 있어" },
            { "물품을 건네러", "네게 물건을 가져다주러 가" },
            { "물품 전달 대기 · 같은", "물건 건네려고 같은 행성에서 만날 때를 기다려" },
            { "물품 전달 대기 · 걸어", "걸어서 닿을 수가 없어서 물건 들고 기다려" },
            { "물품 전달 대기", "물건 건넬 때를 기다리고 있어" },
            { "물품 전달을 위해 고도", "높이 차가 커서 물건을 못 건네고 있어" },
            { "가방에 자리를 비워", "물건을 다 못 건네서 다시 줄 때를 기다려" },
            { "개 전달", "네게 물건을 건넸어" },
            { "자동 플레이 준비", "일할 준비 중이야" },
            { "저장된 자동 플레이", "저장해 둔 일 이어 가는 중이야" },
            { "작업을 재개", "하던 일을 다시 시작하고 있어" },
            { "이미 결제한 건설 위치", "지을 자리가 막혀서 기다리고 있어" },
            { "초 뒤에 다시 확인", "잠깐 기다렸다가 다시 볼 거야" },
            { "건설 위치까지 비행 중", "지을 곳까지 날아가고 있어" },
            { "원격 수송", "다른 행성에서 짐을 나르고 있어" },
            { "개척 공장 준비", "다른 행성에 공장을 지을 준비 중이야" },
            { "채굴기와 발전기 설치", "채굴기랑 발전기를 놓고 있어" },
            { "채굴기 입고", "채굴기에서 나온 양을 보고 있어" },
            { "개척 공장 수거", "다른 행성의 공장에서 물건을 챙기고 있어" },
            { "적도 궤도 채집기", "적도에 궤도 수집기를 놓고 있어" },
            { "첫 입고 확인 중", "첫 물건이 들어오는지 보고 있어" },
            { "수출 기지 자재 부족", "화물 정거장 재료가 모자라서 직접 캐러 갈 준비 중이야" },
            { "자동 장전 연결", "발사대에 장전할 벨트가 잘 이어졌나 봐" },
            { "기설 발사대 가동", "발사대에 재료가 오는지 보고 지을 자리도 찾아" },
            { "발사체 도착", "쏜 게 스피어에 닿길 기다려" },
            { "연료 보관함 입고 대기", "상자에 연료가 들어오길 기다려" },
            { "보관함 입고 대기", "상자에 물건이 들어오길 기다려" },
            { "수거 재개", "모자란 만큼 더 가지러 가" },
            { "물류탑 재고 수거", "화물 정거장에서 재고를 챙기고 있어" },
            { "연구 보충용", "연구에 더 쓸 재료를 가져오고 있어" },
            { "연구소 벨트 자동", "연구소 벨트로 큐브를 넣고 있어" },
            { "기존 연구 유지", "먼저 고른 연구 순서를 보고 있어" },
            { "기존 연구소에 부족한 큐브", "연구소에 모자란 큐브를 건넸어" },
            { "흑연 연소", "활성 흑연이 잘 타고 다시 들어오는지 보고 있어" },
            { "석탄 예비분", "석탄을 빼기 전에 활성 흑연을 챙기고 있어" },
            { "충전 완료 설비 회수", "충전 끝난 축전지를 거두고 있어" },
            { "미완성 공장의 자재", "짓다 만 공장에서 재료를 거두고 있어" },
            { "저장된 미완성 공장", "짓다 만 공장을 살펴보고 있어" },
            { "명령이 끝나면 미완성", "짓다 만 공장을 이어 지을 차례를 기다려" },
            { "부족한 라인의 물류역", "모자란 쪽 화물 정거장으로 짐을 옮기고 있어" },
            { "기체와 연구소", "연구소랑 같이 쓸 큐브를 넣었어" },
            { "설치 경로 개선", "설치할 길을 다시 보고 있어" },
            { "전용 보관함 경로 조사", "물건 넣을 상자까지 갈 길을 보고 있어" },
            { "수거 이동", "남는 걸 가지러 가" },
            { " 공급 중", "재료를 대고 있어" },
            { "작업을 일시 정지", "일은 잠깐 쉬고 있어" },
            { "동행 재개", "다시 같이 움직일 준비 중이야" },
            { "동행 중단", "같이 가다 멈췄어" },
            { "추진기가 필요", "드라이브 엔진이 2단계 이상이어야 다른 행성에 갈 수 있어" },
            { "합류 비행", "네 쪽으로 날아가고 있어" },
            { "복귀 연료 대기", "돌아갈 때 쓸 석탄을 기다려" },
            { "본진 복귀 준비", "원래 공장으로 돌아갈 준비 중이야" },
            { "본진 복귀 중", "원래 공장으로 돌아가고 있어" },
            { "현지 동행", "여기서 너랑 같이 다니고 있어" },
            { "본진 작업 대기", "원래 공장 일은 잠깐 멈춰 뒀어" },
            { "작업 행성에서 독립", "여기서 공사할 준비 중이야" },
            { "작업 행성의 지형", "지형이랑 먼저 지어 둔 공장을 보고 있어" },
            { "작업 행성 연결", "일할 행성이 준비되길 기다려" },
            { "플레이어에게 합류", "여기 공장이랑 짓다 만 설비를 보고 있어" },
            { "지정된 공장 행성", "공장 있는 행성으로 돌아갈 때까지 기다려" },
            { "목표 완료 · 처음 행성", "맡은 일은 끝났어. 스피어 일은 원래 공장에 돌아가야 해" },
            { "목표 완료", "맡은 일은 끝났어" },
            { "초 뒤 다시 시작", "잠깐 멈췄어. 다시 시작할 때를 기다려" },
            { "주변의 다른 건설 위치", "근처에 또 지을 만한 데가 있나 봐" },
            { "전진 점프", "막힌 데를 뛰어넘어 보려는 중이야" },
            { "열린 곳으로 이동", "길이 막혀서 좀 넓은 데로 나가고 있어" },
            { "외곽 우회로", "바깥으로 돌아가는 길을 보고 있어" },
            { "막힌 지점을 피해", "막힌 데를 돌아서 작업하던 곳으로 가" },
            { "작업지 착륙 지점", "내릴 자리를 다시 보고 있어" },
            { "행성 내 비행 착륙", "내려서 일할 곳을 확인하고 있어" },
            { "지상 장애물", "막힌 데를 날아서 넘을 준비 중이야" },
            { "작업지까지 행성 비행", "일할 곳까지 날아가고 있어" },
            { "이륙 전 코어", "떠나기 전에 에너지를 채우고 있어" },
            { "이륙 준비", "날아갈 준비 중이야" },
            { "적도 상공 도착", "적도 위에 도착했어" },
            { "착륙 완료", "방금 내렸어" },
            { "항해 중", "행성 사이를 날아가고 있어" },
            { "착륙 중", "내리는 중이야" },
            { "이륙 중", "지금 날아오르고 있어" },
            { "발전소 자재 확인", "발전소에 쓸 재료를 보고 있어" },
            { "연구 재료 확인", "연구에 쓸 재료를 확인하고 있어" },
            { "공급 벨트 경로", "재료 보낼 벨트 길을 찾아" },
            { "광산 전력 복구 자재", "광산에 전기를 다시 연결할 재료를 기다려" },
            { "행성 물류망 연결", "이 행성 물류망을 잇고 있어" },
            { "물류선 도착·수거 완료", "화물선이 가져온 짐을 챙겼어" },
            { "임계 광자 수입선", "광자 받을 길을 이었어. 햇빛이 더 필요해" },
            { "상시 수입 벨트 연결 완료", "화물선 짐을 옮길 벨트는 다 이었어" },
            { "물류 기지 출력 벨트에서", "화물 정거장에서 짐이 나온 걸 확인했어" },
            { "물류 기지 출력 벨트로", "화물 정거장에서 벨트로 첫 짐을 내보내고 있어" },
            { "행성 로딩 중", "장비는 챙겨 두고 행성이 준비되길 기다려" },
            { "추가 채굴기 설치", "채굴기를 더 놓고 있어" },
            { "직접 수거 준비", "직접 가지러 갈 준비 중이야" },
            { "물류 경로 조사", "짐을 옮길 길을 보고 있어" },
            { "궤도 채집기와 수송선", "궤도 수집기랑 화물선을 준비하고 있어" },
            { "원격 광산 준비", "다른 행성에 광산을 지을 준비 중이야" },
            { "기존 광산에서", "광산에서 직접 챙기고 있어" },
            { "같은 항성계의 광맥", "같은 별을 도는 행성들에서 광맥을 찾아" },
            { "개척 공장 설치 완료", "다른 행성에 공장을 지었어" },
            { "조립기 배치", "조립기 자리랑 벨트 길을 보고 있어" },
            { "제련소 배치", "제련소 자리랑 벨트 길을 보고 있어" },
            { "건설과 입출력 연결", "설비를 놓고 양쪽 벨트를 잇고 있어" },
            { "생산과 수출 전용선", "제품을 내보낼 설비를 늘리고 있어" },
            { "추가 제련소 생산", "더 지은 제련소에서 물건이 나오는지 봐" },
            { "수출 기지와 광석", "광석 보낼 화물 정거장이랑 벨트를 짓고 있어" },
            { "저장 탱크로 이동", "저장 탱크 쪽으로 가고 있어" },
            { "공급원 재확인", "재료 받을 곳을 다시 보고 있어" },
            { "정제유 부분 납품", "정제유를 일부 건넸어" },
            { "정제유 실제 출고", "정제유가 얼마나 나오는지 다시 보고 있어" },
            { "연구소 운반 경로", "길이 막혀서 가진 큐브로 연구하고 있어" },
            { "병렬 연구용", "연구 재료 가지러 상자 쪽으로 가" },
            { "연구용 제련", "연구에 쓸 제련품이 얼마나 있나 보고 있어" },
            { "기존 라인이 증설", "먼저 지은 공장이 상자를 채울 수 있을지 보고 있어" },
            { "건설 현장으로 돌아", "남은 설비 지으러 돌아가고 있어" },
            { "기존 공장 배치 유지", "공장은 그대로 두고 설비 자리만 조정하고 있어" },
            { "기존 보관함 확인", "이미 상자가 있어서 더 안 지어" },
            { "보관함 비축 완료", "상자에 필요한 만큼 모았어" },
            { "기존 생산 구역으로", "원래 공장 쪽에 빈자리가 있나 보러 가" },
            { "첫 입고에 부족한", "처음 돌릴 재료를 더 챙기고 있어" },
            { "공급 창고까지 운반", "처음 쓸 재료를 상자로 옮기고 있어" },
            { "공급 창고로 자재", "공급할 상자에 재료를 나르고 있어" },
            { "공급 창고 분할", "상자에 나눠서 넣고 있어" },
            { "첫 생산에 필요한 공급", "처음 돌릴 재료를 상자에 채우고 있어" },
            { "보관함 건설 위치", "상자 놓을 데가 막혀서 다른 수거처를 찾아" },
            { "남은 주문 우회", "남은 주문은 다른 방법으로 채우려고 해" },
            { "착공분 먼저", "일단 공사 시작할 만큼부터 챙기고 있어" },
            { "드론이 닿는", "드론이 닿을 다른 자리를 찾아" },
            { "다른 재고·접근", "다른 데서 물건을 가져올 길을 찾고 있어" },
            { "광맥 경로 재계산", "광맥까지 갈 길을 다시 찾아" },
            { "발전·송전 설비 추가", "전력망에 맞춰 발전기랑 테슬라 타워를 늘리고 있어" },
            { "자재 확보 완료", "필요한 재료를 다 챙겼어" },
            { "건설·전력 검증", "공사랑 전기는 확인했어. 재료 받을 곳이 없는 벨트가 있어" },
            { "일괄 장전 · 건설", "연료를 채우고 공사를 이어 가" },
            { "연구소와 이카루스", "연구소랑 같이 연구 중이야" },
            { "대량 수거 경로", "한꺼번에 가져올 길을 보고 있어" },
            { "대량 수거 중", "연구에 쓸 걸 한꺼번에 챙기고 있어" },
            { "연구소에 연결된", "연구소 벨트로 큐브가 오길 기다려" },
            { "연구소 분류기", "분류기가 옮긴 큐브를 넣고 있어" },
            { "멈춘 연구소에 부족한 큐브 운반", "멈춘 연구소에 큐브를 나르고 있어" },
            { "멈춘 연구소에 부족한 큐브 납품", "멈춘 연구소에 큐브를 건넸어" },
            { "기존 연구소로 부족한", "연구소에 모자란 큐브를 나르고 있어" },
            { "다음 연구분 입고", "다음 연구에 쓸 재료가 오길 기다려" },
            { "기존 조립기에", "먼저 놓은 조립기에 재료를 채우고 있어" },
            { "가동 중인 채굴기로", "돌아가는 채굴기 쪽으로 가고 있어" },
            { "채굴기 생산 대기", "채굴기 기다리면서 다른 데서도 구해 보고 있어" },
            { "가동 중인 채굴기에서", "채굴기에서 물건을 챙기고 있어" },
            { "재고 수거 경로", "재고를 가지러 갈 길을 찾아" },
            { "다시 설치 중", "빠진 걸 다시 놓고 있어" },
            { "건설 예약이나 연결", "먼저 지불한 건 남겨 두고 다시 계획 중이야" },
            { "기존 생산 구역 근처", "공장 근처에서 다른 자리를 찾고 있어" },
            { "연료 식물", "땔 만한 식물을 모으고 있어" },
            { "출력 벨트에 전용", "나오는 쪽에 상자랑 분류기를 잇고 있어" },
            { "전력 연결 설비", "전기를 연결할 설비를 보고 있어" },
            { "다이슨 스피어 설계의 남은", "앞으로 얼마나 더 쏴야 하는지 보고 있어" },
            { "발사 대기 · 다이슨", "쏘기 전에 스피어랑 궤도를 다시 보고 있어" },
            { "레이어가 사라", "쏠 곳이 사라져서 발사를 멈췄어" },
            { "노드, 프레임", "스피어에 빠진 부분이 있어서 발사를 멈췄어" },
            { "발사대 탄약 벨트", "발사대 벨트에 넣을 걸 나르고 있어" },
            { "발사대 공사에 필요한", "발사대 지을 재료를 기다려" },
            { "개척용 자재 보강", "다른 행성에 쓸 재료를 더 챙기고 있어" },
            { "개척 부지 재검토", "다른 행성에 지을 자리를 다시 보고 있어" },
            { "백색 큐브 생산용", "흰 큐브 만들려고 스피어 발전을 시작했어" },
            { "선택한 설계 완성", "고른 설계대로 다 지었어" },
            { "발사 부지 또는", "쏠 자리랑 남은 양을 다시 보고 있어" },
            { "현재 발사·흡수", "발사는 그대로 두고 짐 옮길 길을 다시 찾아" },
            { "벨트 자동 장전 · 예상", "벨트로 채우면 얼마나 쏠 수 있을지 보고 있어" },
            { "기존 발사대의 전력", "발사대 전기랑 탄약, 시야를 다시 보고 있어" },
            { "자동 장전 공급선", "발사대로 가는 벨트를 다시 잇고 있어" },
            { "발사 대기 · 장전", "장전해 둔 게 발사되길 기다려" },
            { "발사기까지 탄약", "쏠 걸 발사기까지 나르고 있어" },
            { "발사 원료 수송망", "발사에 쓸 재료를 더 실어 올 준비 중이야" },
            { "발사용 태양 돛", "쏘는 데 쓸 솔라세일 공장을 따로 짓고 있어" },
            { "전용 탄약 공급선", "발사대에 전기랑 쏠 게 잘 오는지 봐" },
            { "초 뒤 전력·부지", "전기랑 자리를 다시 볼 때까지 기다려" },
            { "발사·전력 확보", "발사대에 전기까지 댈 자리를 찾아" },
            { "발사대 작업 위치로 비행", "발사대 쪽으로 날아가고 있어" },
            { "발사대 작업 위치로 우회", "발사대 쪽으로 돌아서 가" },
            { "쉘 발사용으로 운반", "외피에 쓸 솔라세일을 나르고 있어" },
            { "탄약 공급 재개", "발사대에 쏠 게 다시 들어오는지 봐" },
            { "기존 설비 보존 후", "먼저 지은 건 두고 새 발사 자리를 찾아" },
            { "발사대 공급선 재조사", "발사대에 재료 댈 길을 다시 찾아" },
            { "발사체 라인을", "발사체를 얼마나 만들 수 있을지 다시 계산했어" },
            { "빈 발사기 벨트", "빈 벨트에 쏠 게 다시 오도록 손보고 있어" },
            { "발사기 공급 복구", "발사기에 다시 채울 걸 옮기고 있어" },
            { "발사대 또는 공급", "다른 발사 설비가 돌아가는지 보고 있어" },
            { "광자 생산용 다이슨 구조", "광자를 만들 구조물을 얼마나 지었나 봐" },
            { "스피어 구조 ", "스피어 뼈대랑 외피가 얼마나 됐나 봐" },
            { "다이슨 스피어 선행 연구", "스피어에 필요한 연구부터 보고 있어" },
            { "응력 연구", "연구하면서 발사대도 짓고 있어" },
            { "임무 완료 연구", "임무 완료 연구를 마쳤어" },
            { "연구용 창고에서 첫", "상자에서 첫 연구 큐브를 넣고 있어" },
            { "보유 재료로 기체 연구", "가진 재료로 직접 연구할 준비 중이야" },
            { "연구 보급 종료", "네가 이동을 마칠 때까지 공사를 기다려" },
            { "연구 재료 잔량", "연구 재료가 얼마나 남았는지 보고 있어" },
            { "기존 생산 라인의 실제", "먼저 지은 공장에서 물건이 나오길 기다려" },
            { "회수한 연구 원료", "거둬 온 연구 재료가 잘 들어왔나 봐" },
            { "채굴기와 출력 벨트", "채굴기랑 나가는 벨트를 놓고 있어" },
            { "벨트 끝에 도착", "첫 제품이 벨트 끝까지 오는지 봐" },
            { "출고량 재확인", "상자에서 얼마나 나오는지 다시 봐" },
            { "터빈 출고", "전자기 터빈이 나오는지 보고 있어" },
            { "공급 창고 변경", "상자가 바뀌어서 다음 공사를 다시 시작해" },
            { "완료한 상류 공정", "앞쪽은 그대로 두고 배치를 바꾸고 있어" },
            { "축전지 순환 가동", "빈 축전지를 보낼 준비 중이야" },
            { "빈 축전지 발송", "축전지 보내러 화물 정거장으로 가고 있어" },
            { "행성 간 축전지", "축전지 돌릴 벨트 자리를 보고 있어" },
            { "광물 수출 기지 가동", "광물 보낼 곳이 돌아가는 걸 보고 복귀했어" },
            { "수출 부지 확보 실패", "보낼 자리를 못 찾아서 돌아왔어" },
            { "무인 채굴 입고", "다른 행성에서 캔 걸 받았어" },
            { "생산품을 확인했습니다", "제품이 나온 걸 확인했어" },
            { "기존 공장 연결 복구", "공장에 다시 잇고 있어" },
            { "해안 매립 완료", "메운 땅이랑 공장 사이 간격을 다시 보고 있어" },
            { "기존 설비 생산 대기", "먼저 지은 설비에서 물건이 나오길 기다려" },
            { "보관함 생산 창고 경로", "창고까지 가는 길을 보고 있어" },
            { "연구 원료 보급", "연구 재료를 가져갈 길을 찾아" },
            { "생산 재개 ·", "다시 돌릴 재료를 대고 있어" },
            { "생산 연구소에 ", "연구소에 재료를 보탰어" },
            { "기존 공급선으로 마지막", "남은 연구 재료를 나르고 있어" },
            { "황산 추가 입고", "황산을 더 받고 있어" },
            { "기존 설비 보존, 다른 공급", "지어 둔 건 두고 다른 데서 재료를 구해" },
            { "설비에 직접 가져가는", "모자란 걸 설비까지 직접 가져가고 있어" },
            { "지원 보류", "돕던 일은 잠깐 미뤘어" },
            { "물류선 워퍼 준비", "화물선에 쓸 우주 워퍼를 준비하고 있어" },
            { "왕복 워퍼 제작", "화물선이 오갈 때 쓸 우주 워퍼를 만들고 있어" },
            { "물류선 워퍼 ", "화물선에 우주 워퍼를 보탰어" },
            { "워퍼 보급", "우주 워퍼를 보낼 길을 다시 보고 있어" },
            { "광자 생산용 다이슨 발전", "광자 얻으려고 스피어 발전을 시작했어" },
            { "광자 생산에 필요한", "광자 얻는 데 필요한 연구를 확인하고 있어" },
            { "광선 수신기 일조", "수신기에 햇빛이 들길 기다려" },
            { "광선 수신기와 출력", "수신기랑 벨트 놓을 자리를 다시 찾아" },
            { "광자 생산 모드", "수신기 설정을 확인하지 못했어" },
            { "광선 수신기 재계획", "수신기를 어디에 놓을지 다시 보고 있어" },
            { "임계 광자 수송", "광자를 가져올 길을 보고 있어" },
            { "임계 광자 수출", "다른 행성에서 보낸 광자를 받을 벨트를 이어" },
            { "궤도 채집 원정", "궤도 수집기 놓으러 갈 준비 중이야" },
            { "채집기 등록 확인", "궤도 수집기 확인하고 돌아왔어" },
            { "드론 건설과 공급", "드론이 짓고 공급이 잡히길 기다려" },
            { "채집기 드론 작업", "건설 드론으로 궤도 수집기 짓는 걸 이어 가" },
            { "채집기 건설 예약", "궤도 수집기 지을 자리를 잡아 뒀어" },
            { "설비 공급", "설비에 쓸 재료를 대고 있어" },
            { "생산 라인 먼저", "벨트가 모자랄 것 같아서 공장부터 지어" },
            { "축전지 랙 전력망", "축전지 쪽에 전기가 다시 오길 기다려" },
            { "건설 드론 대기", "건설 드론을 기다리고 있어" },
            { "축전지 충전 속도", "축전지 충전할 자리를 살펴보고 있어" },
            { "현지 회수 도구", "짓다 만 걸 거둘 수 있는지 보고 있어" },
            { "최종 라인의 빈 연결", "마지막 공장에 빠진 연결을 고치고 있어" },
            { "최종 설비의 연결", "마지막 설비를 다시 잇고 있어" },
            { "최종 배치의 모든", "마지막 설비까지 다 지었어" },
            { "미완성 공장 확인 완료", "짓다 만 공장은 다 살펴봤어" },
            { "전용 보관함과 기존", "상자랑 생산량을 확인하고 있어" },
            { "증설 재조사 대기", "더 지을 수 있는지 다시 볼 때를 기다려" },
            { "채굴해 ", "광석을 캐서 돌아왔어" },
            { "수출용 광맥", "광석을 캐서 보낼 길을 찾아" },
            { "수출 기지로 첫 화물", "캔 광석이 화물 정거장에 닿길 기다려" },
            { "연료 일괄 장전 중", "연료를 한꺼번에 채우고 있어" },
            { "연구소 공급선에 회수분", "거둔 재료를 연구소 쪽에 돌려놨어" },
            { "공급 경로 변경", "재료 댈 길을 바꾸고 있어" },
            { "다른 공급 경로", "다른 데서 재료를 받을 길을 찾아" },
            { " · station ", "재료 가지러 화물 정거장에 가고 있어" }
        };
        private static readonly string[,] actions={
            { "작업대 놓을 자리", "조립기 놓을 곳을 찾고 있어" },
            { "작업대로 이동", "조립기로 가고 있어" },
            { "다른 행성에서 공격", "다른 행성에서 공격이 잦아들길 기다려" },
            { "미결제 전력", "전에 짓던 공장에 전기를 댈 방법을 찾아" },
            { "이미 지불한 건설", "드론이 전에 맡긴 건물을 지으러 가길 기다려" },
            { "완공 · 전용 창고", "상자에 남은 솔라세일을 챙기고 있어" },
            { "공유 투입구", "재료를 같이 받을 곳을 확인했어" },
            { "중간재 보충", "연구에 쓸 부품을 가져올 길을 찾아" },
            { "수거 경로와 우회로", "물건을 가지러 갈 길을 찾아" },
            { "다른 조달 경로", "다른 곳에서 재료를 구해 볼게" },
            { "이번 착공", "공사에 쓸 수 있게 쉬고 있는 기계를 가져와" },
            { "수출 기지 첫 입고", "보낼 짐이 화물 정거장에 잘 들어오는지 봐" },
            { "축전지 랙", "축전지를 충전할 곳을 확인하고 있어" },
            { "항성계 광맥", "근처 행성에서 광맥을 찾고 있어" },
            { "원격 광맥", "다른 행성의 광맥을 보고 있어" },
            { "원격 채굴 선행", "다른 행성에서 캐려면 필요한 연구가 있어" },
            { "수출 기지 자재", "다른 행성에 세울 화물 정거장 부품을 챙기고 있어" },
            { "광선 수신기", "광선 수신기에서 광자가 나오는지 봐" },
            { "연구소별로 확보한", "연구소마다 남은 큐브로 연구하고 있어" },
            { "해시", "연구가 얼마나 남았는지 보고 있어" },
            { "연구 일시 정지", "연구가 쉬는 동안 다른 재료를 챙길게" },
            { "출장 준비를 잠시", "출장 준비를 잠시 미뤘어" },
            { "물류 기지 작업을 잠시", "화물 정거장은 조금 있다가 다시 볼게" },
            { "기존 연구 대기열", "먼저 고른 연구가 끝나길 기다려" },
            { "기존 연구소", "연구소에 모자란 큐브를 채우고 있어" },
            { "연구 선행 조건", "다음에 뭘 연구할지 보고 있어" },
            { "선행 연구 해금", "먼저 필요한 연구가 끝나길 기다려" },
            { "개척 설비", "다른 행성에 지은 건 두고 다른 길을 찾아" },
            { "개척 재개", "다른 행성에 쓸 재료를 더 챙기는 중이야" },
            { "발전 단지용 석탄", "발전소까지 석탄을 나를 길을 만들고 있어" },
            { "착공 자재", "공사에 쓸 부품을 만들고 있어" },
            { "발전 단지", "발전소를 늘리고 있어" },
            { "전력이 모자라 가동", "전기가 다시 들어오길 기다리고 있어" },
            { "발전·송전", "전기가 모자라서 발전소 놓을 곳을 봐" },
            { "전력망과 공장", "공장에 전기가 충분한지 보고 있어" },
            { "가방 정리", "가방에 자리를 만들고 있어" },
            { "동료 창고까지", "내 상자까지 갈 길을 찾고 있어" },
            { "수입 기지 부지", "짐을 받을 화물 정거장 자리를 찾아" },
            { "공동 생산용 물류 기지", "같이 쓸 화물 정거장 자리를 찾아" },
            { "물류 기지의 화물", "화물 정거장에 짐을 받으러 가" },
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
            { "흑연 공급", "화력 발전기에 활성 흑연을 보낼 벨트를 잇고 있어" },
            { "건설 부지", "건물 자리랑 벨트 놓을 길을 찾아" },
            { "선행 설비 연구", "먼저 필요한 설비부터 연구할게" },
            { "전력망 증설", "공장에 전기를 더 끌어오고 있어" },
            { "건설 완료", "{b} 다 지었어" },
            { "검증 완료", "채굴기랑 전력 연결까지 확인했어" },
            { "Hub export", "다른 행성에 짐 보낼 준비를 했어" },
            { "연구소에서 매트릭스", "연구소에서 큐브를 쓰고 있어" },
            { "다음 단계 공장", "연구 재료가 모여서 다음 공장을 지어" },
            { "생산 연구소에 다이아몬드", "연구소에 다이아몬드를 채워 줬어" },
            { "수소 항성계", "수소를 실어 올 준비 중이야" },
            { "다이슨 스피어 전면", "스피어 다 지었어" },
            { "최종 출력에서", "마지막 벨트까지 물건이 나왔어" },
            { "첫 석탄", "화력 발전기에 석탄을 넣고 있어" },
            { "Dyson SP", "스피어에 뼈대랑 외피를 붙이고 있어" },
            { "보관함 옆 부지", "철 상자 옆에 기어 공장 자리를 봐" },
            { "장거리 원료 벨트", "원료 벨트를 나눠서 잇고 있어" },
            { "입고 대기", "물건이 들어오길 기다려" },
            { "풍력 ", "풍력 발전 쪽을 보고 있어" },
            { " 장전 ", "발사기에 쏠 걸 채웠어" },
            { "수거", "물건을 챙기고 있어" },
            { "운반 중", "짐을 옮기고 있어" },
            { "이동 중", "일할 곳으로 가고 있어" },
            { "위치로 이동", "작업할 곳으로 가고 있어" },
            { "부지", "지을 자리를 보고 있어" },
            { "연결 중", "설비를 잇고 있어" },
            { "×", "필요한 수량을 챙기고 있어" },
            { "확보 중", "필요한 걸 챙기고 있어" },
            { "확보 대기", "필요한 게 모이길 기다려" },
            { "연구 중", "연구하고 있어" },
            { "연구 완료", "연구를 마쳤어" },
            { "연구 준비", "연구할 준비 중이야" },
            { "연구 재료", "연구 재료를 보고 있어" },
            { "대기 중", "잠깐 기다리는 중이야" }
        };
        private static readonly string[,] namedActions={
            { "^(.+?)에 첫 .+ 투입 중", "{item}에 처음 쓸 연료를 넣고 있어" },
            { "^작업대에서 (.+?) 만드는 중", "조립기에서 {item:을} 만들고 있어" },
            { "^작업대에서 (.+?) 만들 준비", "조립기에서 {item:을} 만들 준비 중이야" },
            { "^(.+?) 연구 재료 대기", "연구에 쓸 {item:이} 모자라" },
            { "^(.+?) 재고가 이미 충분", "{item:이} 충분해서 안 가도 돼" },
            { "^가방 정리 · (.+?) (?:전용 보관함|동료 창고|[0-9]+개)", "{item:을} 상자에 넣고 있어" },
            { "^(.+?) 원료 전용 채굴기", "{item:을} 캘 채굴기를 놓고 있어" },
            { "^(.+?) (?:개척 공장 준비|원격 공장 부지)", "다른 행성에서 {item} 만들 자리를 찾아" },
            { "^(.+?) 개척 공장 수거", "다른 행성에서 {item:을} 챙기고 있어" },
            { "^(.+?) (?:원정 준비|무인 채굴 원정|항성계 물류)", "다른 행성에서 {item:을} 가져올 준비 중이야" },
            { "^(.+?) (?:상시 원료 수입|상시 수입 벨트)", "화물 정거장에 {item} 받을 벨트를 이어" },
            { "^(.+?) 수입 기지의 연구용", "화물 정거장에서 연구에 쓸 {item:을} 가져와" },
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
            { "^(.+?) 적도 궤도 채집기", "{item:을} 모을 궤도 수집기를 적도에 놓고 있어" },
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
            { "^(.+?) 연구 완료", "{item} 연구를 마쳤어" },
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
            { "^(.+?) [0-9]+/[0-9]+$", "{item} 수량을 보고 있어" }
        };
        internal static string PartName(string s)
        {
            string block=BlockName(s);
            return block;
        }
        private static string BlockName(string s)
        {
            int i=s.IndexOf("Blocks ",StringComparison.Ordinal);
            if(i<0) return "설비";
            string key=s.Substring(i+7).Split(new char[]{' ','\n','/'})[0].TrimEnd("0123456789".ToCharArray());
            switch(key)
            {
                case "Import": return "수입 광석 제련소";
                case "Wish": return "요청 물품";
                case "ImportShips": case "MineFleet": case "Ships": return "화물선";
                case "GasFleet": return "궤도 수집기";
                case "Pad": case "PadBox": case "GraphitePad": case "Depot": case "ColliderBank": case "ImportReserve": return "공급용 화물 정거장";
                case "Landing": case "LandingSlot": case "MineInlet": case "GasInlet": return "수입용 화물 정거장";
                case "Ore": case "Well": return "광산";
                case "Reform": case "Refine": case "RefineMore": return "원유 정제소";
                case "RefineryKits": return "원유 정제 설비 공장";
                case "Crack": return "정제유 분해 시설";
                case "Smelt": return "제련소";
                case "ImportFe": return "철 제련소";
                case "Copper": case "ImportCu": return "구리 제련소";
                case "Magnet": return "자석 제련소";
                case "Bricks": return "석재 제련소";
                case "Crystal": return "규소 결정 공장";
                case "Alloy": return "티타늄 합금 공장";
                case "Kits": return "건설 부품 공장";
                case "Drones": return "화물 드론 공장";
                case "Boosters": case "Thrusters": return "추진체 공장";
                case "Fusion": return "소형 핵융합 발전소";
                case "Heat": return "화력 발전기";
                case "LaunchDeuterium": return "중수소 설비";
                case "Component": return "스피어 부품 공장";
                case "Rocket": return "로켓 공장";
                case "Silos": return "수직 발사대";
                case "Frame": case "LaunchFrame": return "프레임 재료 공장";
                case "Nanotube": case "LaunchTubes": return "탄소 나노튜브 공장";
                case "Graphene": return "그래핀 공장";
                case "Container": return "입자 용기 공장";
                case "Ring": return "초자기장 고리 공장";
                case "QChip": return "양자 칩 공장";
                case "Casimir": return "카시미르 결정 공장";
                case "TiCrystal": return "티타늄 결정 공장";
                case "Glass": return "유리 공장";
                case "Prism": case "Prisms": return "프리즘 공장";
                case "PadLens": return "중력 렌즈 공장";
                case "Exciters": return "플라즈마 익사이터 공장";
                case "Circuit": return "회로 기판 공장";
                case "Turbine": return "전자기 터빈 공장";
                case "Gear": return "기어 공장";
                case "Tap": return "공급 벨트";
                case "Crew": case "Drone": return "화물 드론";
                case "Coat": case "SprayBase": return "스프레이 분사기";
                case "Lifeline": return "티타늄 직접 운송";
                case "Carbon": return "활성 흑연 공장";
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
                case "Spray": return "스프레이 분사기";
                case "WindKits": return "풍력 발전기 공장";
                case "Wind": return "풍력 발전기";
                case "SiloStock": return "수직 발사대";
                case "Deuterium": return "중수소 설비";
                case "Ejectors": return "전자기 레일 이젝터";
                case "Coil": return "자기 코일 공장";
                case "TiGlass": return "티타늄 유리 공장";
                case "Strange": return "기묘체 공장";
                case "Rod": return "연료봉 공장";
                case "Sail": return "솔라세일 공장";
                case "Broadband": return "입자 광대역 공장";
                default: return "물류 설비";
            }
        }
        // Work on a row of the station network reads "Blocks <name> <step> <text of
        // the builder>". Leaves the builder's text in the line, without the title.
        private static readonly string[] pairedNames={"Cube valve","Crack valve","Reform valve","Launch inlet","Wide inlet",
            "Heat reserve","Drone stock","Spray survey"};
        private static readonly string[] rowSteps={"lifeline kit","processors visit","gas inlet","processors","turbines","manifest",
            "parts","partwalk","collect","recover","export","survey","flight","repair","inlet","setup","clear","fleet","limit","orbit","place","coat",
            "wind","plan","kit"};
        internal static bool RowWork(ref string line,out string step)
        {
            step=null;
            if(line!="Blocks" && !line.StartsWith("Blocks ",StringComparison.Ordinal)) return false;
            string rest=line.Substring(6).Trim(), name=null, phase="";
            line="";
            if(rest.Length==0) { step="공장 작업 중"; return true; }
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
                case "kit": case "lifeline kit": case "manifest": case "fleet": case "orbit": step=block+" 재료 준비 중"; break;
                case "survey": case "plan": step=block+" 부지 확인 중"; break;
                case "clear": step="건설 부지 정리 중"; break;
                case "flight": step="원정 중"; break;
                case "recover": step=block+" 정리 중"; break;
                case "repair": step="빠진 설비 복구 중"; break;
                case "wind": step=block+" 전력 연결 준비 중"; break;
                case "turbines": step="풍력 발전기 가지러 가는 중"; break;
                case "limit": step="화물 정거장 설정 조정 중"; break;
                case "inlet": step="발사 재료 수급 설정 중"; break;
                case "gas inlet": step="수입용 화물 정거장 설정 중"; break;
                case "parts": step=PartName("Blocks "+name)+" 부품 받는 중"; break;
                case "partwalk": step=PartName("Blocks "+name)+" 부품 받으러 이동 중"; break;
                case "collect": step="발사 재료 수거 중"; break;
                case "export": step="공급 벨트 연결 중"; break;
                case "setup": step=block+" 가동 준비 중"; break;
                case "processors": step="화물선용 프로세서 수거 중"; break;
                case "processors visit": step="프로세서 수급 설정 확인 중"; break;
                case "coat": step="스프레이 분사기 설치 위치 확인 중"; break;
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
        // These terms also occur in raw status messages emitted by other workers.
        // Keep input matching intact and translate only text headed to the UI.
        internal static string StatusText(string s)
        {
            if(string.IsNullOrEmpty(s)) return s;
            return s.Replace("작업대","조립기").Replace("추진기","드라이브 엔진").Replace("본진","원래 공장")
                .Replace("궤도 채집기","궤도 수집기").Replace("채집기","궤도 수집기").Replace("물류탑","화물 정거장")
                .Replace("물류선","화물선").Replace("운반선","화물선").Replace("자재","재료").Replace("라인","설비");
        }
        internal static string Plain(string status)
        {
            if(string.IsNullOrEmpty(status)) return null;
            int end=status.IndexOf(" event=",StringComparison.Ordinal);
            string s=(end<0 ? status : status.Substring(0,end)).Trim();
            if(s.StartsWith("작업대 설치 · ",StringComparison.Ordinal) || s.Contains("\n작업대 설치 · "))
                return "제작용 조립기를 놓고 있어";
            int split=Math.Max(s.LastIndexOf('\n'),s.LastIndexOf(" / ",StringComparison.Ordinal));
            if(split>0 && split+3<s.Length && s[split]!='\n' && char.IsDigit(s[split+3]))
                split=Math.Max(s.LastIndexOf('\n'),s.LastIndexOf(" / ",split-1,StringComparison.Ordinal));
            if(split>=0) s=s.Substring(split+(s[split]=='\n' ? 1 : 3)).Trim();
            if(split>=0 && status.Contains(" / "+s) && System.Text.RegularExpressions.Regex.IsMatch(s,"^[가-힣 ]{1,24}$"))
                return StatusText(s)+" 쪽을 챙기고 있어";
            if(s.StartsWith("기체 제작과 병행해 ")) s=s.Substring("기체 제작과 병행해 ".Length);
            if(s.Contains("연구소에서 요청 기술 연구 중")) return "연구소에서 맡긴 기술을 연구하고 있어";
            if(s.StartsWith("공격으로 파손된 설비 복구",StringComparison.Ordinal)) return "공격으로 부서진 내 설비를 다시 짓고 있어";
            if(s.Contains("요청 물품 전달 중") || s.Contains("물품을 건네러 이동 중")) return "물건 건네러 가고 있어";
            if(s.Contains("스시벨트 정량 투입")) return "벨트에 재료를 나눠 넣고 있어";
            if(s.Contains("생산 라인 건설까지")) return "생산 설비를 다시 지을 때까지 기다려";
            if(CompanionActivity.RowReason(s) || s.StartsWith("티타늄 부족 · ",StringComparison.Ordinal))
            {
                if(s.StartsWith("재료 부족",StringComparison.Ordinal)) return "모자란 재료를 기다리고 있어";
                if(s.Contains(" 가득 참 · ")) return "가득 찬 쪽에 자리가 나길 기다려";
                if(s.StartsWith("자리 부족",StringComparison.Ordinal)) return "지을 자리가 모자라서 기다려";
                if(s.StartsWith("전력 부족",StringComparison.Ordinal)) return "전기가 모자라서 기다려";
                if(s.StartsWith("연구 해금",StringComparison.Ordinal)) return "필요한 연구가 끝나길 기다려";
                if(s.StartsWith("연구 진행",StringComparison.Ordinal)) return "연구하고 있어";
                if(s.StartsWith("건설 주문",StringComparison.Ordinal)) return "지을 일이 생기길 기다려";
                if(s.StartsWith("공급처",StringComparison.Ordinal)) return "재료 받을 곳을 보고 있어";
                if(s.Contains("수입 칸 설정 변경")) return "수입 칸 설정이 바뀌어서 기다리고 있어";
                if(s.Contains("화물선 왕복")) return "광석 나르는 화물선이 다녀오길 기다려";
                if(s.Contains("생산 라인용 물류")) return "공장에 쓸 화물 정거장을 기다려";
                if(s.Contains("화물선 또는 기지 전력")) return "화물선이나 화물 정거장에 쓸 전기를 기다려";
                if(s.Contains("기지 전력")) return "화물 정거장에 쓸 전기를 기다려";
                if(s.Contains("기지 부지")) return "화물 정거장 놓을 자리를 기다려";
                if(s.Contains("기지 증설 한도")) return "수입 기지를 더 늘릴 수 없어서 기다려";
                if(s.Contains("기지 첫 화물")) return "새 화물 정거장에 첫 짐이 오길 기다려";
                if(s.Contains("기지 재건")) return "철거한 화물 정거장을 다시 지을 때를 기다려";
                if(s.Contains("기지 건설")) return "화물 정거장을 지을 때까지 기다려";
                if(s.Contains("기지 재확인")) return "수입 기지를 다시 볼 때를 기다려";
                if(s.Contains("기지 대기")) return "짐 받을 화물 정거장을 기다려";
                if(s.Contains("기지 · ")) return "화물 정거장 지을 재료가 모자라서 기다려";
                if(s.Contains("기지 재료")) return "화물 정거장 만들 재료를 기다려";
                if(s.Contains("생산 라인용 기지")) return "공장에 쓸 화물 정거장을 기다려";
                if(s.Contains("기존 물품 반출")) return "먼저 있던 짐을 빼고 있어";
                if(s.Contains("보관 공간 부족")) return "짐을 둘 자리가 나길 기다려";
                if(s.Contains("가방 공간 부족")) return "원정 짐 넣을 자리가 모자라서 기다려";
                if(s.Contains("수소 공급 행성 없음")) return "수소 가져올 행성을 못 찾았어";
                if(s.Contains("수소 운송 미확인")) return "궤도 수집기에서 수소가 오는지 아직 확인이 안 됐어";
                if(s.Contains("수입 칸")) return "받을 칸이 비길 기다려";
                if(s.Contains("원정 중단")) return "원정은 멈추고 공급이 달라지길 기다려";
                if(s.Contains("원정 자재")) return "원정에 쓸 재료를 기다려";
                if(s.Contains("화물선 배차")) return "짐 실어 올 화물선을 기다려";
                if(s.Contains("화물선 재료")) return "화물선 만들 재료를 기다려";
                if(s.Contains("광산 전력")) return "광산에 전기가 다시 들어오길 기다려";
                if(s.Contains("채굴 가능한 광맥")) return "캘 만한 광맥을 아직 못 찾았어";
                if(s.Contains("광산 재방문")) return "광산에 다시 갈 때를 기다려";
                if(s.Contains("채집기 설치")) return "궤도 수집기 놓을 때를 기다려";
                if(s.Contains("채집기 재료")) return "궤도 수집기 만들 재료를 기다려";
                if(s.Contains("연구 대기")) return "먼저 필요한 연구가 끝나길 기다려";
                if(s.Contains("수송량")) return "실어 오는 양을 확인하려고 기다려";
                if(s.Contains("행성 내 운송")) return "이 행성 안에서 짐이 옮겨지길 기다려";
                if(s.Contains("수입 설정 대기")) return "수소 받을 칸을 맞출 때까지 기다려";
                if(s.Contains("재시도 대기")) return "다시 시도할 때를 기다려";
                if(s.Contains("제련 대기")) return "티타늄이 나올 때까지 기다려";
                if(s.Contains("제작 대기")) return "필요한 물건이 만들어지길 기다려";
                if(s.Contains("광석 부족")) return "모자란 광석이 들어오길 기다려";
                if(s.Contains("수소 부족")) return "수소가 더 들어오길 기다려";
                return "재료가 들어오길 기다려";
            }
            if(s=="Blocks") return "공장 쪽 일을 보고 있어";
            string step;
            if(RowWork(ref s,out step))
            {
                if(s.Contains("우회로")) return "막힌 곳을 돌아갈 길을 찾아";
                if(s.Length==0) return step+"이야";
            }
            for(int i=0;i<detailedActions.GetLength(0);i++)
                if(s.Contains(detailedActions[i,0])) return detailedActions[i,1];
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
                    return Format(namedActions[i,1],new Values { Item=StatusText(name) });
            }
            for(int i=0;i<actions.GetLength(0);i++)
                if(s.Contains(actions[i,0])) return actions[i,1].Replace("{b}",BlockName(status));
            return step==null ? null : step+"이야";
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
            return "하던 일을 하고 있어";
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
            internal Func<bool> Reason;
            internal string Cue,Text,Subject,Cost,LimitNote;
            internal bool Requote;
            internal int LinkPole;
            internal int Item,Grid;
            internal long Asked;
            internal PlanetaryFreight.Drain Drain;
            internal PlanetFactory Factory;
            internal FactoryInspection.Row Finding;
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
        internal bool Deferred(string subject,float time)
        {
            float ready;
            return cooldown.TryGetValue(subject,out ready) && ready>time;
        }
        internal bool RefreshButtons(float time)
        {
            if(Open==null) return false;
            var q=Open;
            q.Buttons.Clear();
            try
            {
                if(time<q.At+180 && (q.Reason==null || q.Reason()) &&
                    (q.Cue!="hint.drain" || w!=null && w.Npc.Drain(q,"current")))
                {
                    bool offer=false,possible=false;
                    foreach(var option in q.Options)
                    {
                        bool usable=CanDo==null ? option.Action=="" : CanDo(option.Action,q);
                        if(usable) q.Buttons.Add(option);
                        if(option.Action=="" || option.Action=="later") continue;
                        offer=true; possible|=usable;
                    }
                    if(q.Buttons.Count>0 && (!offer || possible)) return true;
                }
            }
            catch(Exception ex) { Companion.HookFailure("question refresh",ex); }
            q.Buttons.Clear();
            if(Showing) { until=time; speech=null; }
            Open=null;
            return false;
        }
        internal void Answered(CompanionLines.Reply reply,float time)
        {
            if(reply.Action=="later" && (Open==null || !RefreshButtons(time) || !Open.Buttons.Contains(reply))) return;
            now=time;
            if(reply.Action=="later") cooldown[Open.Subject]=now+1800;
            Record(reply.Label,true);
            if(Showing) { until=now; speech=null; }
            Open=null;
            reaction=reply.Action=="inspect" ? null : reply.Reaction; reactAt=time+.6f;
        }
        internal void RefuseDrain(CompanionLines.Reply reply,float time)
        {
            string key="hint.drain.stale";
            var lines=CompanionLines.Find(ref key);
            Answered(new CompanionLines.Reply { Label=reply.Label,Reaction=lines[rng.Next(lines.Count)] },time);
        }
        internal void RefuseInspection(CompanionLines.Reply reply,float time)
        {
            string key="inspect.stale";
            var lines=CompanionLines.Find(ref key);
            Answered(new CompanionLines.Reply { Label=reply.Label,Reaction=lines[rng.Next(lines.Count)] },time);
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
            if(!Starts(r.Cue,"inspect.") && cooldown.TryGetValue(raw,out ready) && ready>now ||
                answers!=null && r.Finding==null && cooldown.TryGetValue(subject,out ready) && ready>now) return false;
            if(answers==null) return true;
            var q=new Question { Cue=r.Cue,Subject=subject,Item=r.Item,At=now,Text=CompanionLines.Format(raw,values),
                Targets=r.Targets,ValidTarget=r.ValidTarget,Reason=r.True,Asked=GameMain.gameTick,Drain=r.Drain,
                Factory=w==null ? null : w.Site,Grid=w==null ? 0 : r.Cue=="power.spare" ? values.N ?? w.GridId : w.GridId };
            if(r.True!=null && (Starts(q.Cue,"calendar.") || q.Cue=="idle.newyear" || q.Cue=="idle.xmas"))
                q.Reason=()=>Watch.IsToday(q.Cue);
            if(r.Finding!=null) r.Finding.Bind(q);
            if(r.Cue=="hint.drain" && (w==null || !w.Npc.Drain(q,null))) return false;
            // A line may offer to do something only while one of the things it
            // offers can be done.
            bool offer=false,possible=false;
            foreach(var reply in answers)
            {
                string label=CompanionLines.Format(reply.Label,values),text=CompanionLines.Format(reply.Reaction,values);
                if(label==null || label.Length>10 || text==null) continue;
                if((reply.Action=="come" || reply.Action=="follow") && w!=null && w.Npc.Across)
                    text="같이 다닐 수 있는지 먼저 확인할게.";
                var choice=new CompanionLines.Reply { Label=label,Reaction=text,Action=reply.Action };
                bool usable=CanDo==null ? choice.Action=="" : CanDo(choice.Action,q);
                if(r.Finding==null || usable) q.Options.Add(choice);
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
            internal FactoryInspection.Row Finding;
            internal int[] Targets;
            internal Func<int,bool> ValidTarget;
            internal PlanetaryFreight.Drain Drain;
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
                    if(!human && choosing!=null && choosing.Topic==null && (choosing.Priority<80 || Starts(key,"vein.")) &&
                        HeardRecently(text)) { bag.Left.RemoveAt(i); continue; }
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
        private bool HeardRecently(string line)
        {
            for(int i=Log.Count-1;i>=0 && now-Log[i].At<3600;i--)
                if(!Log[i].Human && Log[i].Text==line) return true;
            return false;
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
                case "wish": r.Priority=76; r.Pause=0; r.Radio=true; break;
                case "order": r.Priority=80; r.Pause=Starts(key,"order.done.") ? 10 : 0; r.Radio=true; break;
                case "take": case "put": r.Priority=45; r.Pause=30; break;
                case "coop": r.Priority=45; r.Pause=30; r.Radio=key=="coop.station" || key=="coop.tail" || key=="coop.end" || key=="coop.release"; break;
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
                case "along": r.Priority=89; r.Radio=true; r.Pause=0; break;
                case "escort": r.Priority=82; r.Radio=true; r.Pause=0; break;
                case "ask": r.Radio=key=="ask.item.far"; r.Pause=180; break;
            }
            if(group=="help" || Starts(key,"repair.keep.")) { r.Radio=true; r.Priority=90; r.Pause=0; r.Expires=180; }
            if(key=="import.leave" || key=="import.landed" || key=="import.fetch" || key=="import.reserve" || key=="import.moved") { r.Radio=true; r.Priority=65; r.Pause=5; r.Expires=60; }
            if(key=="wish.away" || key=="wish.back") { r.Priority=90; r.Expires=60; }
            if(key=="bench.hand") { r.Priority=81; r.Pause=600; r.Radio=false; }
            if(key=="hint.drain" || key=="hint.drain.back") { r.Priority=65; r.Pause=0; r.Expires=60; }
            if(key=="launch.stuck") r.Pause=1800;
            if(key=="fog.mend" || key=="fog.mended") { r.Priority=60; r.Radio=true; r.Pause=600; r.Expires=60; }
            if(key=="link.lost") { r.Priority=67; r.Pause=180; r.Expires=30; }
            if(key=="power.cold") { r.Priority=86; r.Pause=300; r.Expires=30; }
            if(key=="meet.days") { r.Radio=true; r.Pause=3600; }
            if(key=="shared.power") { r.Priority=85; r.Pause=5; }
            if(key=="work.wait" || key=="work.stopped" || key=="work.room" || key=="work.clear")
            { r.Priority=50; r.Radio=true; r.Pause=300; }
            if(key=="bench.start" || key=="bench.done" || Starts(key,"belt.long."))
            { r.Pause=180; r.Expires=12; }
            if(key=="stock.refill" || key=="vein.low") { r.Pause=120; r.Expires=12; }
            if(key=="fly.land" || key=="fly.home" || key=="fly.space" || key=="import.leave" || key=="launch.stuck") r.Expires=12;
            if(Starts(key,"remote.") || Starts(key,"warp.") || Starts(key,"wind.") ||
                Starts(key,"reuse.") || Starts(key,"clean.") || Starts(key,"cube.feed.") || key=="cube.second")
            { r.Radio=true; r.Priority=58; r.Pause=300; r.Expires=16; }
            if(key=="help.wind" || key=="help.grid") { r.Priority=62; r.Pause=120; r.Expires=12; }
            if(key=="player.reconnected" || key=="player.recipe.running") { r.Pause=300; r.Expires=10; }
            if(Starts(key,"player.build.") || key=="player.build") r.Expires=8;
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
            // Let completion carry some of the workshop news instead of always announcing the start.
            if(cue=="bench.start" && cooldown.ContainsKey("bench.start") && rng.Next(2)==0) return;
            if(cue=="bench.done" || cue=="belt.long.done" || cue=="vein.out")
            {
                string prior=cue=="bench.done" ? "bench.start" : cue=="vein.out" ? "vein.low" : "belt.long.start";
                queue.RemoveAll(old=>old.Cue==prior && old.Item==item && old.Place==place);
            }
            if(cue=="wish.back") queue.RemoveAll(old=>old.Cue=="fly.home");
            if(cue=="fly.home" && queue.Exists(old=>old.Cue=="wish.back")) return;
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
            if(Starts(cue,"tech.") || cue=="tech" || cue=="order.research")
                r.V.Tech=name==null ? null : name.TrimEnd('!');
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
        internal bool Inspection(string cue,CompanionLines.Values values,FactoryInspection.Row row,string tail,bool asked)
        {
            now=Time.unscaledTime;
            if(asked) Record(Choose("me.inspect",new CompanionLines.Values(),true),true);
            var request=Rule(cue);
            request.Finding=row;
            if(row!=null) request.Item=row.First.Proto;
            choosing=request; quoting=false;
            string raw;
            try { raw=Choose(cue,values,false); }
            finally { choosing=null; quoting=false; }
            if(raw==null) return false;
            answering=cue!="inspect.hint";
            string line=CompanionLines.Format(raw,values)+tail;
            if(row!=null && Open!=null)
            {
                if(Open.LimitNote!=null) line+=" "+Open.LimitNote;
                if(Open.Cost!=null) line+=" ("+Open.Cost+")";
                Open.Text=line;
            }
            Record(line,false);
            return true;
        }
        internal bool InspectionReady { get { return reaction==null && Time.unscaledTime>=last+3; } }
        private string lastSubject;
        private static string SpeechSubject(string cue)
        {
            if(cue=="bench.start" || cue=="bench.done") return "bench";
            if(Starts(cue,"belt.long.")) return "belt.long";
            if(Starts(cue,"vein.")) return "vein";
            if(Starts(cue,"player.build.") || cue=="player.new" || cue=="player.night") return "player.build";
            if(Starts(cue,"remote.")) return "remote";
            if(Starts(cue,"idle.matrix")) return "idle.matrix";
            if(Starts(cue,"visit.")) return "visit";
            if(Starts(cue,"clean.")) return "clean";
            if(Starts(cue,"cube.feed.")) return "cube.feed";
            if(Starts(cue,"made.") || cue=="rate") return "production";
            if(Starts(cue,"sphere.")) return "sphere";
            if(Starts(cue,"count.")) return "count";
            if(Starts(cue,"take.")) return "take";
            if(Starts(cue,"work.") && cue!="work.stopped" && cue!="work.clear") return "work";
            return cue;
        }
        private void Speak()
        {
            if(reaction!=null || Showing && Open.Finding!=null && now<until) return;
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
                        r.Topic==null && (r.Priority<80 || Starts(r.Cue,"vein.")) && SpeechSubject(r.Cue)==lastSubject ||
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
                    key=="player.changes.mine" || key=="player.changes.one")) v.What=CompanionActivity.ItemName(best.Place);
                if(v.What==null && key!="recall.give" && key!="hint.box" && key!="coop.jam") v.What=v.Item ?? (key=="coop.power" ? "공장" : null);
                if(v.What!=null && (key=="hint.drain" || key=="hint.drain.back"))
                    v.What=v.What.Replace(" 물류탑 "," 화물 정거장 ");
                if(key=="land.full" && v.What!=null && v.What.EndsWith("대 줄",StringComparison.Ordinal))
                    v.What=v.What.Substring(0,v.What.Length-2).Replace("정유 ","원유 정제소 ").Replace("핵융합 발전 ","소형 핵융합 발전소 ").Replace("화력 발전 ","화력 발전기 ");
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
                if(key=="along.busy" && w.Npc.Expedition!=null) line=w.Npc.AwayNote(true)+". "+line;
                answering=best.Topic!=null;
                Record(line,false);
                lastSubject=SpeechSubject(key);
                if(Starts(key,"idle") && best.Topic==null) cooldown[raw]=now+3600;
                if(key=="bench.start" || key=="bench.done" || key=="vein.low") cooldown[raw]=now+900;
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
                    key=="coop.jam" || key=="coop.use" || key=="coop.end" || key=="work.stopped" || key=="coop.power" || key=="bench.done" || key=="repair.left" ||
                    Starts(key,"player.blueprint") || key=="import.landed" || key=="repair.refused" || Starts(key,"save.") || Starts(key,"launch.") || key=="repair.wait" || key=="coop.release" ||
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
                previousTopic=null; lastSubject=null;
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
                v=voice; Npc=npc; game=npc.World; home=npc.CampaignPlanet; joined=GameMain.gameTick;
            }
            internal string PlanetAt(int id)
            {
                var p=game.galaxy==null ? null : game.galaxy.PlanetById(id);
                return p==null ? null : p.displayName;
            }
            private string PlanRemark(ItemProto proto)
            {
                string specific="player.build."+proto.ID;
                if(v.rng.Next(2)==0 && CompanionLines.Find(ref specific)!=null && specific!="player.build") return specific;
                return v.rng.Next(5)==0 ? "player.build" : "player.build."+BuildingKind(proto);
            }
            private static string BuildingKind(ItemProto item)
            {
                return item.ID==2105 || item.ID==2316 ? "other" : Kind(item.prefabDesc);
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
                    if(tech==null) return;
                    int product;
                    productsByTech.TryGetValue(id,out product);
                    if(MatchesTech(tech)) v.Post("tech."+id,product,name:tech.name);
                    else v.Post("tech",name:tech.name);
                }
                catch(Exception ex) { Fail(ex); }
            }
            private void Mark(ItemProto item,bool announce)
            {
                var d=item.prefabDesc;
                string k=BuildingKind(item);
                if(first.Add(k) && announce) v.Post("first."+k,item.ID);
                if(d!=null && item.ID==2104 && d.isStellarStation && first.Add("stellar") && announce) v.Post("first.stellar",item.ID);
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
                        v.Post(PlanRemark(proto),proto.ID,1,delay:3,sum:true);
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
                    if(paste && (Hits(recentGhosts,3)>=40 || wave.Large))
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
                            v.Post("player.blueprint.done",count:b.Total,valid:()=>!b.Cancelled && b.Left==0,delay:3);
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
                    string k=BuildingKind(proto);
                    float when;
                    if(!placed.TryGetValue(k,out when) || t-when>=360)
                        v.Post(v.rng.Next(5)==0 ? "work" : "work."+k,proto.ID,1,delay:2,sum:true);
                    if(f==local && Around) { lastOwn=proto.ID; ownAt=t; }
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
            private bool LandedAt(int id)
            {
                return id>0 && !Npc.Following && Npc.Expedition==null && Npc.Body!=null &&
                    !Npc.Body.sailing && Npc.Body.planetId==id;
            }
            private bool AtDestination(int id)
            {
                var trip=Npc.Trip;
                return trip==null ? LandedAt(id) : trip.Stage==1 && trip.TargetPlanet!=null && trip.TargetPlanet.id==id;
            }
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
                    if(e.Tick>0 && GameMain.gameTick-e.Tick>900 &&
                        (Starts(cue,"fly.") || Starts(cue,"along.") || cue=="import.leave" || cue=="bench.start")) continue;
                    if(Starts(cue,"along."))
                    {
                        v.Post(cue,topic:cue=="along.chat" ? null : "result");
                        continue;
                    }
                    if(cue=="help.wind" || cue=="help.grid" || cue=="remote.bar" || cue=="clean.belts")
                    {
                        v.Post(cue,e.Item,e.Count,place:e.Place);
                        continue;
                    }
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
                    if(cue=="hint.drain")
                    {
                        var request=Rule(cue);
                        v.queue.RemoveAll(r=>r.Cue==cue);
                        if(v.Allowed(request) && v.queue.Count<128 && e.Drain!=null)
                        {
                            request.Drain=e.Drain; request.Item=e.Item; request.Place=e.Place;
                            request.V.N=e.Count; request.V.What=e.What; request.Expires+=v.now;
                            v.queue.Add(request);
                        }
                        continue;
                    }
                    if(cue=="hint.drain.back")
                    {
                        v.Post(cue,e.Item,e.Count,e.What,place:e.Place);
                        continue;
                    }
                    if(cue=="power.spare")
                    {
                        v.Post(cue,count:e.Count);
                        continue;
                    }
                    if(cue=="bench.hand") v.queue.RemoveAll(r=>r.Cue=="bench.none");
                    if(cue=="mine.fuel" || cue=="mine.refuel" || cue=="bench.start" || cue=="ore.short" || cue=="bench.hand" || Starts(cue,"belt.long.") || cue=="ground.given")
                    {
                        v.Post(cue,e.Item,e.Count,place:e.Place);
                        continue;
                    }
                if(cue=="fly.home")
                    {
                        int homeId=e.Place;
                        v.Post(cue,e.Item,place:homeId,valid:()=>LandedAt(homeId));
                        continue;
                    }
                    if(cue=="fly.land")
                    {
                        // The goods can be booked in after the flight: an arrival is only announced while it is still true.
                        int landed=e.Place;
                        Func<bool> there=()=>AtDestination(landed);
                        if(there()) v.Post(cue,e.Item,place:landed,valid:there);
                        continue;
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
                    if(Starts(cue,"wish."))
                    {
                        int item=e.Item;
                        if(cue=="wish.away" || cue=="wish.back")
                        {
                            if(cue=="wish.away") v.queue.RemoveAll(r=>r.Cue=="wish.accept" ||
                                r.Cue=="order.supply" || r.Cue=="order.research" || r.Cue=="order.factory");
                            v.Post(cue,name:e.What,valid:()=>Npc.WishCue(cue,item),topic:"result");
                        }
                        else if(cue=="wish.part" || cue=="wish.ready" || cue=="wish.accept")
                            v.Post(cue,item,valid:()=>Npc.WishCue(cue,item));
                        else v.Post(cue,item,e.Count,name:e.What);
                        continue;
                    }
                    if(cue=="import.leave")
                    {
                        int target=e.Place;
                        v.Post(cue,e.Item,place:target,valid:()=>Npc.Trip!=null && Npc.Trip.Stage==0 &&
                            Npc.Trip.TargetPlanet!=null && Npc.Trip.TargetPlanet.id==target);
                        continue;
                    }
                    if(cue=="land.full") { v.Post(cue,e.Item,name:e.What); continue; }
                    bool immediate=Starts(cue,"vein.") || Starts(cue,"error") || Starts(cue,"order.") ||
                        Starts(cue,"hand.") || Starts(cue,"launch.") || cue=="bag.full" || Starts(cue,"save.");
                    v.Post(cue,e.Item,e.Count>0 ? e.Count : 1,name:cue=="coop.jam" || cue=="say.cannot.come" ? e.What : null,delay:immediate ? 0 : 3,place:e.Place,sum:cue!="repair.left" && cue!="bench.done" && cue!="import.landed");
                }
            }

            internal void Sample()
            {
                human=game.mainPlayer; body=Npc.Body;
                if(human==null) return;
                planet=body!=null && body.planetData!=null ? body.planetData : game.galaxy==null ? null : game.galaxy.PlanetById(Npc.Planet);
                factory=planet==null ? null : planet.factory;
                PlanetName=planet==null ? null : planet.displayName;
                distance=!Npc.Following && Npc.Expedition==null && body!=null && planet!=null && body.planetData==human.planetData && !Npc.Offscreen ?
                    (body.position-human.position).magnitude : float.PositiveInfinity;
                if(local!=human.factory)
                {
                    hungry=previousHungry=null; delayed.Clear(); scan=1; scanAt=0;
                    survey=1; fuelCount=0; watchRecipe=0; checkBatch=null; markHint=null; duplicate=null;
                    faults=new Dictionary<int,Fault>(); shelves.Clear(); spare.Clear(); found.Clear();
                    if(local!=null) { local.onPrebuildChange-=Ghost; local.onUpgrade-=Upgrade; local.beforeDismantle-=LocalRemove; }
                    local=human.factory;
                    if(local!=null) { local.onPrebuildChange+=Ghost; local.onUpgrade+=Upgrade; local.beforeDismantle+=LocalRemove; }
                    belts.Clear(); lastOwn=lastProto=0; nearby.Clear();
                    wave=null; recentGhosts.Clear();
                }
                kind=CompanionActivity.Describe(Npc,out material);
                if(lastRaw!=Npc.Status) { lastRaw=Npc.Status; plain=CompanionLines.Plain(lastRaw); }
                if(material!=null && (material.Length>32 || material.Contains("Blocks") || material.Contains(" · ") ||
                    material.Contains("생산망") || material.Contains("event=") || material.Contains("/"))) material=null;
                Description=Npc.Running && !Npc.Finished && (!Npc.Waiting || Npc.WaitingItem<=0 ||
                    lastRaw!=null && (lastRaw.Contains("건설 위치가 막혀") || lastRaw.StartsWith("복귀 연료 대기",StringComparison.Ordinal))) && string.IsNullOrEmpty(Npc.RevampStatus) ? plain : null;
                if(kind=="craft" && (Description==null || lastRaw.Contains("기체 제작 중 ")) && material!=null && Npc.Body!=null && Npc.Body.mecha!=null)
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
            private readonly Dictionary<int,int> bagBefore=new Dictionary<int,int>();
            private bool bagKnown;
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
                    if(item>0)
                    {
                        string cue=delta>0 ? "visit.more" : "visit.less";
                        int prior;
                        // Observe matching changes, without claiming who moved the stock.
                        if(bagKnown && Ready(human.package) && human.package.size<=256)
                        {
                            bagBefore.TryGetValue(item,out prior);
                            if(human.package.GetItemCount(item)-prior==-delta)
                                cue=delta>0 ? "visit.deposit" : "visit.bag";
                        }
                        v.Post(cue,item,Math.Abs(delta),place:local.planetId);
                    }
                }
                inspected=local; window=id;
                generation=id>0 ? FactoryStock.Generation(local,id) : 0;
                if(generation<=0) return;
                counted=Snapshot(id,opened);
                bagBefore.Clear();
                var bag=human.package;
                bagKnown=counted && Ready(bag) && bag.size<=256;
                if(bagKnown) for(int i=0;i<bag.size;i++) Add(bagBefore,bag.grids[i].itemId,bag.grids[i].count);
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
                    if(!Npc.Visiting && Npc.FollowShare<.02f)
                        v.Post(firstFlight ? "fly.go" : "fly.first",name:target.displayName,valid:()=>Npc.Destination==target);
                    firstFlight=true;
                }
                if(Npc.Running && target!=null) Description=target.displayName+(Npc.HomeFlight ? "에 복귀하는 중" : "에 합류하는 중");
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
                    if(Npc.Running && returning.ArrivalKnown && planet!=null)
                    {
                        int arrived=planet.id;
                        v.Post("fly.home",name:PlanetName,valid:()=>LandedAt(arrived),delay:1);
                    }
                    if(!Npc.Running || returning.ArrivalKnown || returning.Interrupted) returning=null;
                }
                if(Npc.Running && trip!=null && trip.TargetPlanet!=null)
                    Description=trip.Stage==0 ? trip.TargetPlanet.displayName+"에 가고 있어" :
                        trip.Stage==1 ? trip.TargetPlanet.displayName+"에서 일하고 있어" : "돌아가는 중이야";
                Description=CompanionLines.StatusText(Npc.RequestWait) ?? Description;
                if(trip!=null && trip.TargetPlanet!=null && t-spaceSince>90)
                { v.Post("fly.space",trip.Purpose,name:trip.TargetPlanet.displayName,valid:()=>Npc.Trip==trip && trip.Stage==0); spaceSince=float.PositiveInfinity; }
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
                            else if(Npc.Running && !Npc.Visiting) v.Post(!Npc.HoldsBase ? "player.leaves.follow" : firstLeave ? "player.leaves" : "player.leaves.first",name:previousHuman.displayName,valid:()=>awayFrom!=0 && human.planetData==null);
                            firstLeave=true;
                        }
                        if(here!=null && here.id==awayFrom)
                        {
                            awayFrom=0;
                            v.Post(t-departed<600 ? "player.returns" : built-awayBuilt>=25 ? "player.returns.built" : "player.returns.long",count:built-awayBuilt,valid:()=>human.planetData==here);
                        }
                        else if(here!=null && here.factory!=null && here.factory.entityCount>0 && Npc.Across)
                            v.Post("player.arrives.factory",name:here.displayName,valid:()=>human.planetData==here && here.factory!=null && here.factory.entityCount>0 && Npc.Across);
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

            private readonly Dictionary<int,int> nearby=new Dictionary<int,int>();
            private readonly Queue<float> belts=new Queue<float>();
            private int lastOwn;
            private float ownAt;
            private int rowLength,lastProto;
            private Vector3 lastPlace,lastDelta;
            private void NearbyBuild(ItemProto proto,Vector3 pos)
            {
                string k=BuildingKind(proto);
                int n;
                nearby.TryGetValue(proto.ID,out n);
                nearby[proto.ID]=++n;
                if(k!="belt" && k!="sorter" && (n==10 || n==100)) v.Post(n==10 ? "player.ten" : "player.hundred",proto.ID);
                if(k=="belt" && Hits(belts,12)>=24) { belts.Clear(); v.Post("player.belts"); }
                Vector3 delta=pos-lastPlace;
                if(k!="belt" && k!="sorter" && proto.ID==lastProto && delta.sqrMagnitude>1 &&
                    delta.sqrMagnitude<400 && (delta-lastDelta).sqrMagnitude<1) rowLength++;
                else rowLength=0;
                if(rowLength==4) { v.Post("player.row",proto.ID); Remember("recall.row",proto.ID); }
                lastProto=proto.ID; lastDelta=delta; lastPlace=pos;
                if(n==1) v.Post("player.new",proto.ID);
                if(k=="power" && powerState>0 && proto.prefabDesc.isPowerGen)
                    v.Post("player.generator",proto.ID,valid:()=>powerState>0);
                if(k!="belt" && k!="sorter" && Sun<-.2f && n>1)
                    v.Post("player.night",proto.ID,valid:()=>Around && Sun<0);
                if(waiting>0 && k=="storage") v.Post("player.box",proto.ID);
                if(lastOwn==proto.ID && t-ownAt<12) v.Post("coop.same",proto.ID);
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
                if(idle!=idling && human.isAlive) v.Post(idle ? "player.idle" : "player.back",valid:()=>idling==idle);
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
                if(danger && !attack) v.Post("enemy.attack",valid:()=>attack);
                if(EnemyGround.Active && CompanionConstruction.EndAttack(factory,danger))
                {
                    var site=factory;
                    v.Post("enemy.end",valid:()=>EnemyGround.Active && OnSite && factory==site && !attack && CompanionConstruction.Quiet(site));
                }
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
                if(Npc.Escort!=null || Npc.Visiting && need==0) { sameAt=changeAt=t; return; }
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
                if((Starts(key,"hint.") || key=="work.stopped") && !Starts(key,"hint.drain") && !v.answering)
                {
                    if(markHint!=null) markHint();
                    markHint=null; hintAfter=t+180;
                }
                if(key=="work.stopped") starved=saidStopped=true;
                if(key=="work.done") { reported=built; donePending=false; }
            }
            internal bool Valid(Request r)
            {
                if(Npc.Visiting && r.Topic==null && (Starts(r.Cue,"work") || Starts(r.Cue,"idle") ||
                    r.Cue=="stalled" || r.Cue=="escort.end")) return false;
                if(Npc.Escort!=null && r.Topic==null && (Starts(r.Cue,"work") || Starts(r.Cue,"idle") ||
                    Starts(r.Cue,"ask.") || r.Cue=="stalled" || r.Cue=="near.busy" || r.Cue=="escort.end")) return false;
                if(r.Topic=="command" && (r.Cue=="say.come" && Npc.Escort!="come" ||
                    r.Cue=="say.follow" && Npc.Escort!="follow" || r.Cue=="say.work" && Npc.Escort!=null)) return false;
                if(r.Cue=="along.here" || r.Cue=="along.chat" || r.Cue=="along.resume")
                    return Npc.Visiting && !Npc.GoingHome && human.planetData!=null && LandedAt(human.planetData.id);
                if(r.Cue=="along.home" || r.Cue=="along.rest")
                    return !Npc.AlongPending && LandedAt(Npc.CampaignPlanet) && Npc.Running==(r.Cue=="along.home");
                if(r.Cue=="along.go") return Npc.Following && !Npc.HomeFlight && !Npc.GoingHome;
                if(r.Cue=="along.back") return Npc.HomeFlight && Npc.Following;
                if(r.Cue=="along.fuel") return Npc.Visiting && Npc.GoingHome && !Npc.Following;
                if(r.Cue=="along.wait" || r.Cue=="along.busy" || r.Cue=="along.accept") return Npc.AlongPending && !Npc.Visiting;
                if(r.Topic=="joke") return true;
                if(Starts(r.Cue,"idle.matrix.") && r.Cue!="idle.matrix."+Steps) return false;
                if(r.Topic=="go" && !Npc.Running || r.Topic=="rest" && Npc.Running) return false;
                if(r.Cue=="hint.drain.back") return true;
                if(r.Cue=="hint.drain") return OnSite && local!=null && local.planetId==r.Place && Npc.Running;
                if((Starts(r.Cue,"hint.") || r.Cue=="work.stopped") && (!OnSite || Building || t<hintAfter)) return false;
                if(!Npc.Running && r.Topic==null && (r.Cue=="error" || r.Cue=="player.watch" || r.Cue=="walk.together" ||
                    Starts(r.Cue,"hand.") || Starts(r.Cue,"fly.") || Starts(r.Cue,"player.leaves") ||
                    r.Cue=="solar.site" || r.Cue=="ships.fetch" || r.Cue=="mine.fuel" || r.Cue=="mine.refuel" || r.Cue=="fireice.use" || r.Cue=="skip.row" ||
                    r.Cue=="coop.extend" || r.Cue=="coop.tail" || r.Cue=="coop.end" || r.Cue=="coop.use" || r.Cue=="home.resumed" ||
                    Starts(r.Cue,"work") || Starts(r.Cue,"ask.") || Starts(r.Cue,"fuel.") || Starts(r.Cue,"near.") ||
                    Starts(r.Cue,"stuck.") || Starts(r.Cue,"belt.long.") || r.Cue=="ground.given" ||
                    Starts(r.Cue,"bench.") || Starts(r.Cue,"idle") && r.Cue!="idle.rest" && r.Cue!="idle.complete" ||
                    Starts(r.Cue,"order.") && !Starts(r.Cue,"order.done.") && r.Cue!="order.pause" ||
                    Starts(r.Cue,"repair.") || Starts(r.Cue,"launch.") || r.Cue=="stalled")) return false;
                if(Starts(r.Cue,"player.removes.") && r.Place>0 && (local==null || r.Place!=local.planetId)) return false;
                if((Npc.Trip!=null || Npc.Following) && (!r.Radio && !Starts(r.Cue,"work.") || Starts(r.Cue,"meet."))) return false;
                if(Starts(r.Cue,"sphere.") && r.V.N.HasValue && (sphere<r.V.N.Value || sphere>r.V.N.Value+1)) return false;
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
                    case "idle.together": return built>=10 && humanBuilt>=10;
                    case "idle.matrix": return Steps>=2 && Steps<=6;
                    case "idle.stellar": return first.Contains("stellar");
                    case "idle.early": return Steps==1;
                    case "idle.launch": return Steps==7;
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
                if(r.Cue=="tech.long" && LDB.techs!=null)
                {
                    var current=LDB.techs.Select(tech);
                    if(current!=null && current.name!=null) r.V.Tech=current.name.TrimEnd('!');
                }
                if(r.Cue=="wish.away") r.V.Planet=Npc.AwayNote(true);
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
                    Npc.Expedition==null && !body.sailing && local.entityPool!=null; }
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
            // Count the full survey separately from the small sample of help targets.
            private int surveyFuel,fuelCount,fuelGrid;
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
            private bool FullStack(StorageComponent box)
            {
                // Refuse broken links and cycles rather than guessing at free space.
                int left=64;
                while(box.previousStorage!=null)
                {
                    var below=box.previousStorage;
                    if(--left==0 || below.nextStorage!=box) return false;
                    box=below;
                }
                left=64;
                while(box!=null)
                {
                    if(--left<0 || Box(box.entityId)!=box || !box.isFull) return false;
                    var above=box.nextStorage;
                    if(above!=null && above.previousStorage!=box) return false;
                    box=above;
                }
                return true;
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
                    if(box!=null && box.isFull && FedBox(id) && FullStack(box)) return "hint.box";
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
                    if(cue=="hint.fuel" && (fuelGrid!=largest || fuelCount<need)) continue;
                    int n=0;
                    Fault[] group=null;
                    long tick=GameMain.gameTick;
                    for(int i=list.Count-1;i>=0;i--)
                    {
                        Fault f=list[i];
                        if(!Current(f,cue)) { f.Cue=null; list.RemoveAt(i); continue; }
                        if(answer==null && (f.Told || f.Built<=0 || tick-f.Built<3600 ||
                            tick-f.Since<(cue=="hint.box" || cue=="hint.station" ? 7200 : cue=="hint.ammo" ? 1800 : 0))) continue;
                        if(group==null) group=new Fault[cue=="hint.fuel" ? Math.Min(10,fuelCount) : need];
                        group[n++]=f;
                        if(n==group.Length) break;
                    }
                    if(n<need) continue;
                    if(n<group.Length) Array.Resize(ref group,n);
                    Fault first=group[0];
                    int count=cue=="hint.fuel" ? fuelCount : n;
                    string content=cue=="hint.box" ? BoxItem(first.Id) : null;
                    int[] ids=Array.ConvertAll(group,x=>x.Id);
                    Func<int,bool> valid=id=>{
                        foreach(var part in group) if(part.Id==id) return Current(part,cue);
                        return false;
                    };
                    if(answer!=null)
                    { answer.Targets=ids; answer.ValidTarget=valid; answer.Cue=cue; answer.Item=first.Proto; answer.V.N=count; answer.V.What=content; return true; }
                    markHint=()=>{ foreach(var part in group) part.Told=true; };
                    v.Post(cue,first.Proto,count,content,valid:()=>!Building && Array.TrueForAll(group,x=>Current(x,cue)) &&
                        (cue!="hint.fuel" || fuelGrid==largest && count==fuelCount) &&
                        (cue!="hint.box" || content==BoxItem(first.Id)));
                    var request=v.queue.FindLast(x=>x.Cue==cue && x.Item==first.Proto);
                    if(request!=null) { request.Targets=ids; request.ValidTarget=valid; }
                    return true;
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
            private bool RunningAgain(Fault f)
            {
                Fault current;
                AssemblerComponent a;
                return Exists(f.Id) && faults.TryGetValue(f.Id,out current) && current==f &&
                    local.entityPool[f.Id].protoId==f.Proto && FactoryStock.Foreign(local,f.Id) &&
                    Machine(f.Id,out a) && a.recipeId>0 && a.replicating;
            }
            private void Survey()
            {
                if(!OnSite || GameMain.isPaused) return;
                InspectRecipe();
                long tick=GameMain.gameTick;
                if(fuelGrid!=largest) { fuelGrid=largest; fuelCount=0; surveyFuel=-1; }
                if(survey==1) surveyFuel=0;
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
                    if(cue=="hint.fuel" && surveyFuel>=0) surveyFuel++;
                    Fault f;
                    if(!faults.TryGetValue(id,out f))
                    {
                        if(cue==null) continue;
                        faults[id]=f=new Fault { Id=id,Proto=e.protoId };
                    }
                    if(f.Cue==cue) continue;
                    if(f.Cue!=null)
                    {
                        if(cue==null && f.Told && (f.Cue=="hint.grid" || f.Cue=="hint.recipe") && RunningAgain(f))
                            v.Post(f.Cue=="hint.grid" ? "player.reconnected" : "player.recipe.running",f.Proto,
                                valid:()=>RunningAgain(f));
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
                if(survey>=end)
                {
                    if(surveyFuel>=0) fuelCount=surveyFuel;
                    survey=1;
                }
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
            private sealed class Hunger
            {
                internal FactoryInspection.Sample Part;
                internal long Since;
            }
            private Dictionary<int,Hunger> hungry,previousHungry;
            private readonly List<Hunger> delayed=new List<Hunger>(8);
            private static float nextInspectionHint;
            private int delayedCount;
            private void RememberInput(int id)
            {
                FactoryInspection.Sample sample=new FactoryInspection.Sample();
                if(hungry.ContainsKey(id) || !sample.Read(factory,id) || sample.Own || !sample.Missing) return;
                Hunger old;
                if(previousHungry==null || !previousHungry.TryGetValue(id,out old) || !old.Part.Same(sample))
                    old=new Hunger { Part=sample,Since=GameMain.gameTick };
                hungry[id]=old;
                if(GameMain.gameTick-old.Since>18000)
                {
                    delayedCount++;
                    if(delayed.Count<8) delayed.Add(old);
                }
            }
            private void InspectionHint()
            {
                if(delayed.Count<8 || !CanHint || t<v.until || v.reaction!=null || v.Open!=null && t<v.Open.At+180 ||
                    Time.realtimeSinceStartup<nextInspectionHint || !CompanionPlugin.InspectionIdle(factory)) return;
                FactoryInspection.Sample live=new FactoryInspection.Sample();
                foreach(var h in delayed) if(!live.Read(factory,h.Part.Id) || !h.Part.Same(live)) return;
                if(!v.Inspection("inspect.hint",new CompanionLines.Values { N=delayedCount },null,"",false)) return;
                nextInspectionHint=Time.realtimeSinceStartup+2400;
                Debug.Log("DSP Layout Planner site search: inspect hint machines="+delayedCount+" planet="+factory.planetId);
            }
            private void Machines()
            {
                var sys=factory==null ? null : factory.factorySystem;
                if(!OnSite) { hungry=previousHungry=null; delayed.Clear(); scan=1; return; }
                if(t<scanAt || sys==null || sys.assemblerPool==null || sys.labPool==null || factory.entityPool==null) return;
                if(scan==1)
                {
                    previousHungry=hungry; hungry=new Dictionary<int,Hunger>(); delayed.Clear(); delayedCount=0;
                }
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
                    RememberInput(entity);
                    if(!FactoryStock.Foreign(factory,entity)) continue;
                    int item=factory.entityPool[entity].protoId,n;
                    stopped.TryGetValue(item,out n);
                    stopped[item]=n+1;
                    Fault f;
                    if(faults.TryGetValue(entity,out f) && !f.Told && f.Built>0 && f.Proto==item &&
                        GameMain.gameTick-f.Built>=3600)
                    {
                        List<Fault> group;
                        if(!newStops.TryGetValue(item,out group)) newStops[item]=group=new List<Fault>(10);
                        if(group.Count<10) group.Add(f);
                    }
                }
                if(scan<end) return;
                InspectionHint();
                Array.Copy(scanning,holders,6);
                feedMask=scanFeeds; missingMask=scanMask; badCount=0;
                foreach(var pair in stopped)
                    if(pair.Value>badCount) { badCount=pair.Value; badItem=pair.Key; }
                List<Fault> fresh;
                if(badCount>=10 && !starved && newStops.TryGetValue(badItem,out fresh) && fresh.Count==10 &&
                    CanHint && fresh.TrueForAll(StillStopped))
                {
                    markHint=()=>{ foreach(var part in fresh) part.Told=true; };
                    v.Post("work.stopped",badItem,badCount,valid:()=>OnSite && !Building && fresh.TrueForAll(StillStopped));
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
                else if(Npc.SphereOrder || Npc.Visiting) Progress=sphere;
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
            internal static bool IsToday(string key) { return DateCue(DateTime.Now)==key; }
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
                if(built>=10 && humanBuilt>=10) options.Add("idle.together");
                if(Steps>=2 && Steps<=6) options.Add(v.rng.Next(2)==0 ? "idle.matrix" : "idle.matrix."+Steps);
                if(first.Contains("stellar")) options.Add("idle.stellar");
                if(first.Contains("power") && Steps==1) options.Add("idle.early");
                if(Steps==7) options.Add("idle.launch");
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
                        r.Cue=Npc.Finished ? "say.progress.done" : Npc.Goal==CompanionGoal.Automatic && !Npc.SphereOrder && !Npc.Visiting ? "say.progress.none" : again && Progress>0 ? "say.again.progress" : Progress==0 ? "say.progress.early" : "say.progress"; r.V.N=Progress; break;
                }
            }
        }
    }
}
