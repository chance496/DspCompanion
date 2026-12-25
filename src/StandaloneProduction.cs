using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal enum ProductionOrderKind : byte { Layout, Chain, Stockpile }

    internal sealed class ProductionOrder
    {
        internal ProductionOrderKind Kind;
        internal int Planet, Recipe, Product;
        internal double Rate;
        internal Vector3 Landing;
        internal SavedWork Terminal;
        internal bool RepairTerminal;

        internal void Write(BinaryWriter writer)
        {
            writer.Write((byte)((byte)Kind | (RepairTerminal ? 128 : 0))); writer.Write(Planet); writer.Write(Recipe); writer.Write(Product); writer.Write(Rate);
            writer.Write(Landing.x); writer.Write(Landing.y); writer.Write(Landing.z);
        }

        internal static ProductionOrder Read(BinaryReader reader)
        {
            byte mode = reader.ReadByte();
            var order = new ProductionOrder { Kind = (ProductionOrderKind)(mode & 127), RepairTerminal = (mode & 128) != 0, Planet = reader.ReadInt32(),
                Recipe = reader.ReadInt32(), Product = reader.ReadInt32(), Rate = reader.ReadDouble(),
                Landing = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()) };
            if (order.Kind > ProductionOrderKind.Stockpile || order.Planet <= 0 || order.Recipe <= 0 || order.Product <= 0 ||
                !(order.Rate >= 0.01 && order.Rate <= 100000) || !(order.Landing.sqrMagnitude > 0.5f && order.Landing.sqrMagnitude < 1.5f))
                throw new InvalidDataException("잘못된 F7 생산 목표 기록입니다.");
            return order;
        }

        internal bool HasAllParts(PlanetFactory factory)
        {
            if (Terminal == null || Terminal.Planet != Planet || Terminal.Parts.Length == 0) return false;
            for (int i = 0; i < Terminal.Parts.Length; i++)
                if (!Terminal.Issued[i] || Terminal.Owners[i] <= 0 || !ConstructionRecovery.Matches(factory, Terminal.Owners[i], Terminal.Parts[i]))
                    return false;
            return true;
        }

        internal bool Installed(PlanetFactory factory)
        {
            return HasAllParts(factory) && ConstructionRecovery.RequiredConnections(factory, Terminal);
        }
    }

    internal sealed class StandaloneProduction : IAutomaticConstruction, IInterplanetaryRun
    {
        private readonly ProductionOrder order;
        private readonly PlanetFactory factory;
        private IAutomaticConstruction job;
        private int[] outputs, outputArms;
        private ConstructionRecovery repair;
        private long nextCheck;
        public string Status { get; private set; }
        public bool Complete { get; private set; }
        public bool Travelling { get { var trip = job as IInterplanetaryRun; return trip != null && trip.Travelling; } }

        internal StandaloneProduction(ProductionOrder order)
        {
            this.order = order;
            factory = AutomationActor.Current.factory;
            if (factory == null || factory.planet.id != order.Planet) throw new InvalidOperationException("저장된 생산 목표의 행성에 도착해야 합니다.");
            StartWork();
        }

        private void StartWork()
        {
            RecipeProto recipe = LDB.recipes.Select(order.Recipe);
            if (recipe == null || recipe.Results == null || !recipe.Results.Contains(order.Product))
                throw new InvalidOperationException("저장된 레시피와 생산품을 확인할 수 없습니다.");
            bool installed = order.HasAllParts(factory);
            if (order.Terminal != null && (!installed || !ConstructionRecovery.RequiredConnections(factory, order.Terminal)))
            {
                repair = ConstructionRecovery.RepairFinal(GameMain.data, order);
                Status = "저장된 최종 설비의 연결을 현장에서 복구합니다.";
                return;
            }
            if (order.Kind == ProductionOrderKind.Stockpile)
                job = new StockpileProduction(recipe, order.Product, order.Rate, installed);
            else if (!installed)
                job = order.Kind == ProductionOrderKind.Layout ? (IAutomaticConstruction)new AutoBuilder(recipe, order.Product, order.Rate) :
                    new ProductionChain(recipe, order.Product, order.Rate);
            else if (order.Kind == ProductionOrderKind.Layout) Complete = true;
            else
            {
                var paid = order.Terminal;
                outputs = paid.Owners.Where((id, i) => paid.Parts[i].desc.isBelt && paid.Parts[i].output == null &&
                    paid.Parts[i].paramCount > 0 && paid.Parts[i].parameters[0] == order.Product).ToArray();
                outputArms = paid.Owners.Where((id, i) => {
                    var p = paid.Parts[i];
                    return p.desc.isInserter && p.filterId == order.Product && p.input != null &&
                        p.input.recipeId == order.Recipe && p.output != null && p.output.desc.isBelt;
                }).ToArray();
                if (outputs.Length == 0) throw new InvalidOperationException("건설된 최종 라인의 출력 벨트를 확인해 주세요.");
            }
            Status = job != null ? job.Status : Complete ? "저장된 최종 배치의 모든 설비가 완성되었습니다." : "이미 건설한 최종 벨트의 실제 생산품 대기 중";
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused) return;
            if (repair != null)
            {
                repair.Tick(); Status = repair.Status;
                if (repair.Complete) { repair.Dispose(); repair = null; StartWork(); }
                return;
            }
            if (job != null)
            {
                job.Tick();
                var layout = job as AutoBuilder;
                var chain = job as ProductionChain;
                var stock = job as StockpileProduction;
                var final = layout != null ? layout.ConstructionWork : chain != null ? chain.TerminalWork : stock.TerminalWork;
                if (final != null) order.Terminal = final;
                Complete = job.Complete; Status = job.Status;
                return;
            }
            if (GameMain.gameTick < nextCheck) return;
            nextCheck = GameMain.gameTick + 30;
            if (AutomationActor.Current.factory != factory) throw new InvalidOperationException("저장된 F7 최종 라인이 있는 행성이 바뀌었습니다.");
            if (!order.Installed(factory)) { StartWork(); return; }
            if (HasProduct())
            {
                FactoryStock.Changed(factory);
                Complete = true;
                Status = "저장된 최종 생산 라인에서 생산품을 확인했습니다.";
            }
        }

        private bool HasProduct()
        {
            foreach (int id in outputArms)
            {
                var arm = factory.factorySystem.inserterPool[factory.entityPool[id].inserterId];
                if (arm.itemId == order.Product && arm.itemCount > 0) return true;
            }
            foreach (int id in outputs)
            {
                var belt = factory.cargoTraffic.beltPool[factory.entityPool[id].beltId];
                var path = factory.cargoTraffic.GetCargoPath(belt.segPathId);
                if (path == null) continue;
                int end = Math.Min(path.pathLength, belt.segIndex + belt.segLength);
                for (int cell = Math.Max(0, belt.segIndex); cell < end; cell++)
                {
                    Cargo cargo; int cargoId, offset;
                    if (path.GetCargoAtIndex(cell, out cargo, out cargoId, out offset) && cargo.item == order.Product) return true;
                }
            }
            return false;
        }

        internal void ResumeOrderSupply()
        {
            var chain = job as ProductionChain;
            if (chain != null) chain.ResumeAfterExpedition();
            var layout = job as AutoBuilder;
            if (layout != null) layout.ResumeAfterExpedition();
        }

        public void Dispose() { if (job != null) job.Dispose(); if (repair != null) repair.Dispose(); }
    }
}
