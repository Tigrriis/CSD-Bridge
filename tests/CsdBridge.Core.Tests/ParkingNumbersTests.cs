using System.Collections.Generic;
using CsdBridge.Core.Drawing;
using Xunit;

namespace CsdBridge.Core.Tests
{
    public class ParkingNumbersTests
    {
        private static readonly List<Point2> Space = new List<Point2>
        {
            new Point2(0, 0), new Point2(2.6, 0), new Point2(2.6, 5.4), new Point2(0, 5.4),
        };

        [Fact]
        public void Number_goes_in_the_middle_of_a_space_either_way_round_and_with_a_closing_vertex()
        {
            Point2 c = ParkingNumbers.Centroid(Space);
            Assert.Equal(1.3, c.X, 9);
            Assert.Equal(2.7, c.Y, 9);

            var reversed = new List<Point2>(Space);
            reversed.Reverse();
            reversed.Add(reversed[0]);
            Point2 r = ParkingNumbers.Centroid(reversed);
            Assert.Equal(1.3, r.X, 9);
            Assert.Equal(2.7, r.Y, 9);
        }

        [Fact]
        public void Angled_space_gets_its_area_centroid()
        {
            // A 60° parallelogram: the centroid is the middle of its diagonals.
            var angled = new List<Point2> { new Point2(0, 0), new Point2(3, 0), new Point2(6, 5), new Point2(3, 5) };
            Point2 c = ParkingNumbers.Centroid(angled);
            Assert.Equal(3, c.X, 9);
            Assert.Equal(2.5, c.Y, 9);
        }

        [Fact]
        public void Old_number_inside_a_space_is_found_and_one_outside_is_not()
        {
            Assert.True(ParkingNumbers.Contains(Space, new Point2(1.3, 2.7)));
            Assert.False(ParkingNumbers.Contains(Space, new Point2(3.9, 2.7)));
        }
    }
}
