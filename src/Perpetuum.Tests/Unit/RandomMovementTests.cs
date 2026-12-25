using NSubstitute;
using Perpetuum.EntityFramework;
using Perpetuum.Groups.Gangs;
using Perpetuum.Items;
using Perpetuum.Services.Sessions;
using Perpetuum.Tests.Fakes.Data;
using Perpetuum.Tests.Infrastructure;
using Perpetuum.Units;
using Perpetuum.Zones;
using Perpetuum.Zones.Effects.ZoneEffects;
using Perpetuum.Zones.Movements;
using Perpetuum.Zones.Terrains;
using System;
using System.Drawing;
using Xunit;

namespace Perpetuum.Tests.Unit
{
    /// <summary>
    /// Pins RandomMovement's per-update distance cap to one second's worth of movement.
    /// The idle throttle hands units the accumulated elapsed time (up to ~1s) instead of
    /// per-tick time; a flat 1.0 tile cap made speed > 1.0 NPCs move slower in empty zones.
    /// Uses FakeDb because unit properties resolve their formulas from the aggregatefields table.
    /// </summary>
    [Collection(PerpetuumStaticsCollection.Name)]
    public class RandomMovementTests
    {
        [Fact]
        public void Accumulated_elapsed_time_moves_a_fast_unit_at_full_speed()
        {
            FakeDb fakeDb = FakeDb.Install();
            fakeDb.When("aggregatefields", FakeResultSet.Empty("id", "formula"));

            TestZone zone = CreateZone();

            var unit = new SpeedUnit { Eid = 1 };
            unit.ED = EntityDefault.None;
            unit.BasePropertyModifiers = new PropertyModifierCollection(
                new[]
                {
                    ItemPropertyModifier.Create(Perpetuum.ExportedTypes.AggregateField.speed_max, 2.0),
                    // A real NPC carries slope 4.0; a bare unit defaults to 0.0, which
                    // CheckSlope would reject on every tile.
                    ItemPropertyModifier.Create(Perpetuum.ExportedTypes.AggregateField.slope, 4.0)
                });
            unit.AddToZone(zone, new Position(32, 32, 0));
            unit.CurrentSpeed = 1.0; // Speed = 2.0 tiles/s
            unit.UpdateAllProperties();

            var movement = new RandomMovement(new Position(32, 32, 0), 10);
            movement.Start(unit);
            unit.Direction = 0.0; // north (y decreases); Start picks a random direction

            movement.Update(unit, TimeSpan.FromSeconds(1));

            Assert.Equal(30, unit.CurrentPosition.intY);
        }

        [Fact]
        public void Accumulated_elapsed_time_still_caps_at_one_second_of_movement()
        {
            FakeDb fakeDb = FakeDb.Install();
            fakeDb.When("aggregatefields", FakeResultSet.Empty("id", "formula"));

            TestZone zone = CreateZone();

            var unit = new SpeedUnit { Eid = 1 };
            unit.ED = EntityDefault.None;
            unit.BasePropertyModifiers = new PropertyModifierCollection(
                new[]
                {
                    ItemPropertyModifier.Create(Perpetuum.ExportedTypes.AggregateField.speed_max, 2.0),
                    ItemPropertyModifier.Create(Perpetuum.ExportedTypes.AggregateField.slope, 4.0)
                });
            unit.AddToZone(zone, new Position(32, 32, 0));
            unit.CurrentSpeed = 1.0;
            unit.UpdateAllProperties();

            var movement = new RandomMovement(new Position(32, 32, 0), 10);
            movement.Start(unit);
            unit.Direction = 0.0;

            // 5s of elapsed time (way beyond the throttle's ~1s): the cap still bounds a
            // single update to one second's worth of movement, not teleporting.
            movement.Update(unit, TimeSpan.FromSeconds(5));

            Assert.Equal(30, unit.CurrentPosition.intY);
        }

        private static TestZone CreateZone()
        {
            var altitude = new AltitudeLayer(new ushort[64 * 64], 64, 64);
            var blocks = new Layer<BlockingInfo>(LayerType.Blocks, 64, 64);
            Terrain terrain = new Terrain
            {
                Altitude = altitude,
                Blocks = blocks,
                Slope = new SlopeLayer(altitude)
            };

            TestZone zone = new TestZone();
            zone.Configuration = new ZoneConfiguration { Id = -1, Size = new Size(64, 64) };
            zone.MiningLogHandler = new MiningLogHandler(zone);
            zone.HarvestLogHandler = new HarvestLogHandler(zone);
            zone.ZoneEffectHandler = Substitute.For<IZoneEffectHandler>();
            zone.Terrain = terrain;

            return zone;
        }

        private sealed class TestZone : Zone
        {
            public TestZone()
                : base(Substitute.For<ISessionManager>(), Substitute.For<IGangManager>())
            {
            }
        }

        private sealed class SpeedUnit : Perpetuum.Units.Unit
        {
            protected override void OnUpdate(TimeSpan time)
            {
            }

            public override string InfoString => "speed-unit";
        }
    }
}
