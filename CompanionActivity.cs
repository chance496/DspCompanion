using System;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The panel keeps the whole plan. Above the mecha show only the current
    // operation, even when a research or supply order contains several jobs.
    internal static class CompanionActivity
    {
        internal static string Current(Companion npc)
        {
            if (npc.Finished) return "목표 완료";
            if (!npc.Running) return "일시 정지";
            if (!string.IsNullOrEmpty(npc.RevampStatus)) return Summarize(npc.RevampStatus,null);
            if (npc.Waiting && npc.WaitingItem > 0)
                return Short(LayoutPlanner.ItemName(npc.WaitingItem), " 공급 대기");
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
            if (line.Contains("착륙 중")) return "작업지 착륙 중";
            if (line.Contains("비행 중")) return "작업지로 비행 중";
            if (line.Contains("우회") || line.Contains("벗어나는 중")) return "우회로 찾는 중";
            if (line.Contains("연료칸") || line.Contains("연료 일괄") || line.Contains("일괄 장전")) return "연료 보충 중";
            if (line.Contains("연료 보관함 입고")) return "연료 입고 대기";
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
            return "다음 작업 확인 중";
        }

        internal static bool TryLayout(Vector3 screen, float horizon, int width, int height, float labelWidth, out Rect area)
        {
            area = new Rect();
            if (!(screen.z > 0 && horizon > -0.5f && screen.x >= 0 && screen.x <= width &&
                screen.y >= 0 && screen.y <= height && labelWidth > 0 && labelWidth <= width - 8)) return false;
            float left = Math.Max(4f, Math.Min(width - labelWidth - 4f, screen.x - labelWidth * 0.5f));
            float top = height - screen.y - 32f;
            if (top < 2f) return false;
            area = new Rect((float)Math.Round(left), (float)Math.Round(top), labelWidth, 25f);
            return true;
        }
    }
}
