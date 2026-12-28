using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed class StockpileProduction : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly Player player = AutomationActor.Current;
        private readonly PlanetFactory factory = AutomationActor.Planet.factory;
        private readonly RecipeProto recipe;
        private readonly int item, stack;
        private readonly double target;
        private readonly HashSet<int> imported = new HashSet<int>();
        private ProductionChain chain;
        private AutoBuilder connection;
        private IAutomaticConstruction delivery;
        private MallStock.Box box;
        private bool lineBuilt;
        private long nextTick, nextExpansion;
        private readonly MallStock.Receipts receipts = new MallStock.Receipts();

        public string Status { get; private set; }
        public bool Complete { get; private set; }
        internal SavedWork TerminalWork { get; private set; }
        public bool Travelling { get { var trip = delivery as IInterplanetaryRun; return trip != null && trip.Travelling; } }

        internal StockpileProduction(RecipeProto recipe, int item, double target)
            : this(recipe, item, target, false) { }

        internal StockpileProduction(RecipeProto recipe, int item, double target, bool lineInstalled)
        {
            this.recipe = recipe;
            this.item = item;
            this.target = target;
            lineBuilt = lineInstalled;
            stack = LDB.items.Select(item).StackSize;
            Status = LayoutPlanner.ItemName(item) + " 전용 보관함과 기존 생산량 확인 중";
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused) return;
            if (delivery != null)
            {
                delivery.Tick();
                Status = delivery.Status;
                if (delivery.Complete)
                {
                    var outlet = RemoteProcurement.Outlet(delivery);
                    delivery.Dispose();
                    delivery = null;
                    if (chain != null) chain.ResumeAfterExpedition(outlet);
                    if (connection != null) connection.ResumeAfterExpedition(outlet);
                    FactoryStock.Changed(factory);
                }
                return;
            }
            if (AutomationActor.Current != player || player.factory != factory)
                throw new InvalidOperationException("비축을 시작한 행성이나 세이브가 바뀌었습니다.");
            try { TickFactory(); }
            catch (MissingFactoryFeed need)
            {
                if (!imported.Add(need.Material)) throw;
                if (chain != null) { chain.Dispose(); chain = null; }
                delivery = StationSupply.Recurring(need, FactoryStock.In(factory));
            }
            catch (SupplyShortage need)
            {
                delivery = RemoteProcurement.Start(need.Item, need.Needed, FactoryStock.In(factory),
                    need.Outstanding, need.Inlet, need.BeltQuantity);
            }
            catch (ProductionSiteUnavailable cause)
            {
                int held, capacity;
                if (box == null || !box.StockpileRoom(factory, stack, out held, out capacity) || FactoryStock.BoxRate(factory, box.Entity) <= 0) throw;
                if (chain != null) { chain.Dispose(); chain = null; }
                if (connection != null) { connection.Dispose(); connection = null; }
                lineBuilt = false;
                nextExpansion = GameMain.gameTick + 3600;
                Status = cause.Message + " 기존 보관함 입고를 관찰하며 증설 부지를 다시 조사합니다.";
            }
        }

        private void TickFactory()
        {
            if (chain != null)
            {
                chain.Tick();
                if (chain.TerminalWork != null) TerminalWork = chain.TerminalWork;
                Status = chain.Status;
                if (chain.Complete) { chain.Dispose(); chain = null; lineBuilt = box == null; receipts.Reset(); }
                return;
            }
            if (connection != null)
            {
                connection.Tick();
                Status = connection.Status;
                if (connection.Complete)
                {
                    connection.Dispose(); connection = null; lineBuilt = false;
                    receipts.Reset();
                    FactoryStock.BeforePickup(factory,"depot");
                }
                return;
            }
            long tick = GameMain.gameTick;
            if (tick < nextTick || MuzzleClearance.WaitForGround(factory)) return;
            nextTick = tick + 60;
            int count = 0, capacity = 0;
            if (box == null)
                box = MallStock.In(factory).Where(b => b.Item == item && b.StockpileRoom(factory, stack, out count, out capacity))
                    .OrderByDescending(b => FactoryStock.BoxRate(factory, b.Entity)).ThenBy(b => b.Entity).FirstOrDefault();
            double existing = 0;
            if (box != null)
            {
                if (!box.StockpileRoom(factory, stack, out count, out capacity))
                    throw new ProductionSiteUnavailable("비축 보관함의 입출고 설정 또는 용량이 바뀌었습니다.");
                existing = FactoryStock.BoxRate(factory, box.Entity);
                if (count < capacity)
                {
                    double measured = receipts.Rate(tick, count, target);
                    if (measured < existing && measured + 0.0001 < target)
                    {
                        existing = measured;
                        // The box has no export sorter. Repeated shortfall here is missing physical delivery.
                        lineBuilt = false;
                    }
                }
                if (Monitor(count, capacity, existing)) return;
                if (existing > 0 && tick < nextExpansion)
                {
                    Status = string.Format("{0} {1:N0}/{2:N0}개 · 기존 라인 {3:0.##}개/분 · 증설 재조사 대기", LayoutPlanner.ItemName(item), count, capacity, existing);
                    return;
                }
            }
            double missing = target - existing;
            var known = FactoryStock.In(factory);
            var candidate = box == null ? known : FactoryStock.SpareOutputs(factory, item);
            var outlets = candidate.Where(o => o.ItemId == item && o.SelfFed && o.PerMinute > 0 && (box != null || o.PerMinute + 0.0001 >= missing) &&
                FactoryStock.PickupLoad(factory, o.EntityId) == 0).OrderBy(o => (o.Position - player.position).sqrMagnitude).ToArray();
            if (outlets.Length > 0)
            {
                connection = MallStock.PlanBox(player, item, outlets, known, box == null ? missing : 0, box);
                if (connection != null) { Status = connection.Status; return; }
            }
            if (lineBuilt) throw new ProductionSiteUnavailable("생산 라인은 건설됐지만 전용 보관함까지 연결할 부지나 분류기 용량이 부족합니다.");
            if (box != null)
            {
                double limit = MallStock.InletLimit(factory, box);
                if (limit <= 0)
                    throw new ProductionSiteUnavailable("비축 보관함에 추가 입고 분류기를 연결할 빈 포트가 없습니다.");
                missing = Math.Min(missing, limit);
            }
            chain = new ProductionChain(recipe, item, missing, known, Math.Max(1, box == null ? MallStock.Target(item) : capacity - count),
                new HashSet<int> { item }, true, true, box);
            Status = chain.Status;
        }

        private bool Monitor(int count, int capacity, double rate)
        {
            if (capacity <= 0 || rate <= 0 || count < capacity && rate + 0.0001 < target) return false;
            Complete = count >= capacity;
            Status = string.Format("{0} {1:N0}/{2:N0}개 · {3:0.##}개/분 · {4}",
                LayoutPlanner.ItemName(item), count, capacity, rate, Complete ? "한 상자 비축 완료" : "보관함 자동 입고 중");
            return true;
        }

        public void Dispose()
        {
            if (chain != null) chain.Dispose();
            if (connection != null) connection.Dispose();
            if (delivery != null) delivery.Dispose();
        }
    }
}
