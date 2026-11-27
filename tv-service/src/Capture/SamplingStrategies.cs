using System;
using System.Collections.Generic;
using TizenHueSync.Config;

namespace TizenHueSync.Capture
{
    public sealed class SamplePlan
    {
        public string Mode { get; set; } = "vertical_bars";
        public bool CollapseVerticalBars { get; set; }
        public IReadOnlyList<NormalizedSamplePoint> Points { get; set; } = Array.Empty<NormalizedSamplePoint>();
    }

    public interface ISamplingStrategy
    {
        string Mode { get; }
        SamplePlan BuildPlan(SyncConfig config);
    }

    public static class SamplingStrategyFactory
    {
        public static ISamplingStrategy Create(SyncConfig config)
        {
            if (config.CustomPoints != null && config.CustomPoints.Count > 0)
            {
                return new CustomPointsStrategy();
            }

            return (config.EdgeMode ?? "vertical_bars").Trim().ToLowerInvariant() switch
            {
                "three_sided_gradient" => new ThreeSidedGradientStrategy(),
                "full_perimeter" => new FullPerimeterStrategy(),
                _ => new VerticalBarsStrategy(),
            };
        }
    }

    internal static class EdgeCoordinateHelper
    {
        public static List<NormalizedSamplePoint> GenerateEdgePoints(
            int leftCount, int topCount, int rightCount, int bottomCount,
            double insetX, double insetY)
        {
            var points = new List<NormalizedSamplePoint>(leftCount + topCount + rightCount + bottomCount);

            // Top: Left -> Right
            for (int i = 0; i < topCount; i++)
            {
                double x = (i + 0.5) / topCount;
                points.Add(new NormalizedSamplePoint(ScreenEdge.Top, i, x, insetY));
            }
            // Right: Top -> Bottom
            for (int i = 0; i < rightCount; i++)
            {
                double y = (i + 0.5) / rightCount;
                points.Add(new NormalizedSamplePoint(ScreenEdge.Right, i, 1.0 - insetX, y));
            }
            // Bottom: Right -> Left
            for (int i = 0; i < bottomCount; i++)
            {
                double x = ((bottomCount - 1 - i) + 0.5) / bottomCount;
                points.Add(new NormalizedSamplePoint(ScreenEdge.Bottom, i, x, 1.0 - insetY));
            }
            // Left: Bottom -> Top
            for (int i = 0; i < leftCount; i++)
            {
                double y = ((leftCount - 1 - i) + 0.5) / leftCount;
                points.Add(new NormalizedSamplePoint(ScreenEdge.Left, i, insetX, y));
            }

            return points;
        }
    }

    public sealed class VerticalBarsStrategy : ISamplingStrategy
    {
        public string Mode => "vertical_bars";

        public SamplePlan BuildPlan(SyncConfig config)
        {
            double insetX = Math.Clamp(config.EdgeInsetPercent.Horizontal, 1, 25) / 100.0;
            double insetY = Math.Clamp(config.EdgeInsetPercent.Vertical, 1, 25) / 100.0;
            int left = Math.Clamp(config.EdgeDistribution.Left, 0, 12);
            int right = Math.Clamp(config.EdgeDistribution.Right, 0, 12);

            return new SamplePlan
            {
                Mode = Mode,
                CollapseVerticalBars = true,
                Points = EdgeCoordinateHelper.GenerateEdgePoints(left, 0, right, 0, insetX, insetY)
            };
        }
    }

    public sealed class ThreeSidedGradientStrategy : ISamplingStrategy
    {
        public string Mode => "three_sided_gradient";

        public SamplePlan BuildPlan(SyncConfig config)
        {
            double insetX = Math.Clamp(config.EdgeInsetPercent.Horizontal, 1, 25) / 100.0;
            double insetY = Math.Clamp(config.EdgeInsetPercent.Vertical, 1, 25) / 100.0;
            int left = Math.Clamp(config.EdgeDistribution.Left, 0, 12);
            int top = Math.Clamp(config.EdgeDistribution.Top, 0, 12);
            int right = Math.Clamp(config.EdgeDistribution.Right, 0, 12);

            return new SamplePlan
            {
                Mode = Mode,
                CollapseVerticalBars = false,
                Points = EdgeCoordinateHelper.GenerateEdgePoints(left, top, right, 0, insetX, insetY)
            };
        }
    }

    public sealed class FullPerimeterStrategy : ISamplingStrategy
    {
        public string Mode => "full_perimeter";

        public SamplePlan BuildPlan(SyncConfig config)
        {
            double insetX = Math.Clamp(config.EdgeInsetPercent.Horizontal, 1, 25) / 100.0;
            double insetY = Math.Clamp(config.EdgeInsetPercent.Vertical, 1, 25) / 100.0;
            int left = Math.Clamp(config.EdgeDistribution.Left, 0, 12);
            int top = Math.Clamp(config.EdgeDistribution.Top, 0, 12);
            int right = Math.Clamp(config.EdgeDistribution.Right, 0, 12);
            int bottom = Math.Clamp(config.EdgeDistribution.Bottom, 0, 12);

            return new SamplePlan
            {
                Mode = Mode,
                CollapseVerticalBars = false,
                Points = EdgeCoordinateHelper.GenerateEdgePoints(left, top, right, bottom, insetX, insetY)
            };
        }
    }

    public sealed class CustomPointsStrategy : ISamplingStrategy
    {
        public string Mode => "custom_points";

        public SamplePlan BuildPlan(SyncConfig config)
        {
            var list = config.CustomPoints ?? new List<CustomPointConfig>();
            var points = new List<NormalizedSamplePoint>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                double x = Math.Clamp(p.xCompat(), 0.0, 1.0);
                double y = Math.Clamp(p.Y, 0.0, 1.0);
                double w = Math.Clamp(p.Weight, 0.1, 2.0);
                ScreenEdge edge = ClassifyNearestEdge(x, y);
                points.Add(new NormalizedSamplePoint(edge, i, x, y, w));
            }
            return new SamplePlan
            {
                Mode = Mode,
                CollapseVerticalBars = false,
                Points = points
            };
        }

        private static ScreenEdge ClassifyNearestEdge(double x, double y)
        {
            double dTop = y, dBottom = 1.0 - y, dLeft = x, dRight = 1.0 - x;
            double min = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
            if (min == dLeft) return ScreenEdge.Left;
            if (min == dRight) return ScreenEdge.Right;
            if (min == dTop) return ScreenEdge.Top;
            return ScreenEdge.Bottom;
        }
    }

    internal static class CustomPointCompatExtensions
    {
        public static double xCompat(this CustomPointConfig p) => p.X;
    }
}
