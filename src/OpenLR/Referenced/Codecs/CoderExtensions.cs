// The MIT License (MIT)

// Copyright (c) 2016 Ben Abelshausen

// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:

// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.

// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

using Itinero;
using Itinero.Algorithms;
using Itinero.Algorithms.Collections;
using Itinero.Algorithms.Search.Hilbert;
using Itinero.Algorithms.Weights;
using Itinero.Data.Network;
using Itinero.Graphs;
using Itinero.Profiles;
using OpenLR.Model;
using OpenLR.Referenced.Codecs.Candidates;
using OpenLR.Referenced.Locations;
using OpenLR.Referenced.Scoring;
using System;
using System.Collections.Generic;

namespace OpenLR.Referenced.Codecs
{
    /// <summary>
    /// Helper functions to help with encoding/decoding referenced locations.
    /// </summary>
    public static class CoderExtensions
    {
        /// <summary>
        /// Finds all candidate vertex/edge pairs for a given location reference point.
        /// </summary>
        public static Itinero.Algorithms.Collections.SortedSet<CandidatePathSegment> FindCandidatesFor(this Coder coder, LocationReferencePoint lrp, bool forward, float maxVertexDistance = 40)
        {
            var vertexEdgeCandidates = new Itinero.Algorithms.Collections.SortedSet<CandidatePathSegment>(new CandidateVertexEdgeComparer());
            var vertexCandidates = coder.FindCandidateLocationsFor(lrp, maxVertexDistance);
            foreach (var vertexCandidate in vertexCandidates)
            {
                var edgeCandidates = coder.FindCandidatePathSegmentsFor(vertexCandidate, forward, lrp.FormOfWay.Value, lrp.FuntionalRoadClass.Value,
                    lrp.Bearing.Value);
                foreach (var edgeCandidate in edgeCandidates)
                {
                    vertexEdgeCandidates.Add(edgeCandidate);
                }
            }
            return vertexEdgeCandidates;
        }

        /// <summary>
        /// Finds candidate vertices for a location reference point.
        /// </summary>
        public static IEnumerable<CandidateLocation> FindCandidateLocationsFor(this Coder coder, LocationReferencePoint lrp, float maxVertexDistanceInMeter = 40, 
            float candidateSearchBoxSize = 0.01f)
        {
            // build candidates list.
            var scoredCandidates = new List<CandidateLocation>();
            var lrpCoordinate = new Itinero.LocalGeo.Coordinate((float)lrp.Coordinate.Latitude, (float)lrp.Coordinate.Longitude);

            // get vertices and check their edges.
            var vertices = coder.Router.Db.Network.GeometricGraph.Search((float)lrp.Coordinate.Latitude, (float)lrp.Coordinate.Longitude, candidateSearchBoxSize);
            var candidates = new HashSet<long>();
            var edgeEnumerator = coder.Router.Db.Network.GetEdgeEnumerator();
            foreach (var v in vertices)
            {
                if (candidates.Contains(v))
                { // vertex was already considered.
                    continue;
                }

                var vertexLocation = coder.Router.Db.Network.GetVertex(v);
                var distance = Itinero.LocalGeo.Coordinate.DistanceEstimateInMeter(vertexLocation, lrpCoordinate);
                if (distance < maxVertexDistanceInMeter)
                {
                    candidates.Add(v);

                    // check if there are edges that can be used for the given profile.
                    edgeEnumerator.MoveTo(v);

                    if (coder.Router.TryCreateRouterPointForVertex(v, coder.Profile.Profile, out var location))
                    {
                        scoredCandidates.Add(new CandidateLocation()
                        {
                            Score = Score.New(Score.VERTEX_DISTANCE,
                                $"The vertex score compare to max distance {maxVertexDistanceInMeter}",
                                (float)System.Math.Max(0, (1.0 - (distance / maxVertexDistanceInMeter))), 1), // calculate scoring compared to the fixed max distance.
                            Location = location
                        });
                    }
                }
            }

            if (coder.Profile.UseProjectionCandidates)
            { // White Paper Step 3: projection points may be used even if candidate nodes are found.
                scoredCandidates.AddRange(coder.FindProjectionCandidatesFor(lrpCoordinate, maxVertexDistanceInMeter));
                if (scoredCandidates.Count > 0)
                {
                    return scoredCandidates;
                }
            }

            var candidatesQualityOK = false;
            foreach(var candidate in scoredCandidates)
            {
                if (candidate.Score.Value / candidate.Score.Reference >= 
                    System.Math.Min(coder.Profile.ScoreThreshold + coder.Profile.ScoreThreshold, 0.7))
                { // at least one above threshold, keep it.
                    candidatesQualityOK = true;
                }
            }

            if (!candidatesQualityOK)
            { // no candidates, create a virtual candidate.
                var routerPoints = coder.Router.ResolveMultiple(new Itinero.Profiles.Profile[] { coder.Profile.Profile }, lrpCoordinate.Latitude, lrpCoordinate.Longitude, maxVertexDistanceInMeter);
                if (routerPoints.Count == 0)
                {
                    throw new Exception("No candidates found for LRP: Could not resolve a point at the location.");
                }
                foreach (var routerPoint in routerPoints)
                {
                    var distance = Itinero.LocalGeo.Coordinate.DistanceEstimateInMeter(routerPoint.LocationOnNetwork(coder.Router.Db), lrpCoordinate);
                    scoredCandidates.Add(new CandidateLocation()
                    {
                        Score = Score.New(Score.VERTEX_DISTANCE, string.Format("The vertex score compare to max distance {0}", maxVertexDistanceInMeter),
                            (float)System.Math.Max(0, (1.0 - (distance / maxVertexDistanceInMeter))), 1), // calculate scoring compared to the fixed max distance.
                        Location = routerPoint
                    });
                }
            }
            return scoredCandidates;
        }
        
        /// <summary>
        /// Projects the LRP coordinate onto the lines within the given distance (White Paper Step 2 and 3).
        /// Projections that fall on a vertex are skipped, the vertex is already a candidate node.
        /// </summary>
        private static IEnumerable<CandidateLocation> FindProjectionCandidatesFor(this Coder coder,
            Itinero.LocalGeo.Coordinate lrpCoordinate, float maxDistanceInMeter)
        {
            var routerPoints = coder.Router.ResolveMultiple(new Itinero.Profiles.Profile[] { coder.Profile.Profile },
                lrpCoordinate.Latitude, lrpCoordinate.Longitude, maxDistanceInMeter);
            foreach (var routerPoint in routerPoints)
            {
                if (routerPoint.IsVertex())
                {
                    continue;
                }

                var distance = Itinero.LocalGeo.Coordinate.DistanceEstimateInMeter(routerPoint.LocationOnNetwork(coder.Router.Db), lrpCoordinate);
                yield return new CandidateLocation()
                {
                    Score = Score.New(Score.VERTEX_DISTANCE, $"The projection score compare to max distance {maxDistanceInMeter}",
                        (float)System.Math.Max(0, (1.0 - (distance / maxDistanceInMeter))), 1),
                    Location = routerPoint
                };
            }
        }

        /// <summary>
        /// Finds candidate edges starting at a given vertex matching a given fow and frc.
        /// </summary>
        public static IEnumerable<CandidatePathSegment> FindCandidatePathSegmentsFor(this Coder coder, CandidateLocation location, bool forward, FormOfWay fow, FunctionalRoadClass frc, 
            float bearing)
        {
            var getFactor = coder.Router.GetDefaultGetFactor(coder.Profile.Profile);
            var profile = coder.Profile;
            var relevantEdges = new List<CandidatePathSegment>();
            if (location.Location.IsVertex())
            { // location is a vertex, probably 99% of the time.
                var vertex = location.Location.VertexId(coder.Router.Db);
                var edgeEnumerator = coder.Router.Db.Network.GetEdgeEnumerator(vertex);
                foreach (var edge in edgeEnumerator)
                {
                    var factor = getFactor(edge.Data.Profile);

                    if (factor.Value > 0 && (factor.Direction == 0 ||
                        (forward && (factor.Direction == 1) != edge.DataInverted) ||
                        (!forward && (factor.Direction == 1) == edge.DataInverted)))
                    {
                        var edgeProfile = coder.Router.Db.EdgeProfiles.Get(edge.Data.Profile);
                        var matchScore = Score.New(Score.MATCH_ARC, "Metric indicating a match with fow, frc etc...",
                            profile.Match(edgeProfile, coder.Router.Db.EdgeMeta.Get(edge.Data.MetaId), fow, frc), 2);
                        if (matchScore.Value > 0)
                        { // ok, there is a match.
                          // check bearing.
                            var shape = coder.Router.Db.Network.GetShape(edge);
                            var localBearing = BearingEncoder.EncodeBearing(shape, false);
                            var localBearingDiff = System.Math.Abs(Extensions.AngleSmallestDifference(localBearing, bearing));

                            var bearingScore = Score.New(Score.BEARING_DIFF, "Bearing difference score (0=1 & 180=0)", (1f - (localBearingDiff / 180f)) * 2, 2);
                            relevantEdges.Add(new CandidatePathSegment()
                            {
                                Score = location.Score * (matchScore + bearingScore),
                                Location = location.Location,
                                Path = new EdgePath<float>(edge.To, factor.Value * edge.Data.Distance, edge.IdDirected(), new EdgePath<float>(vertex))
                            });
                        }
                    }
                }
            }
            else
            { // location is not a vertex but a virtual point, try available directions.
                var paths = location.Location.ToEdgePaths(coder.Router.Db, coder.Profile.Profile.DefaultWeightHandlerCached(coder.Router.Db), forward);
                var edgeEnumerator = coder.Router.Db.Network.GetEdgeEnumerator();
                var locationOnNetwork = location.Location.LocationOnNetwork(coder.Router.Db);
                foreach (var path in paths)
                {
                    if (path.From == null)
                    {
                        throw new Exception("An LRP was resolved while at the same time it resolved to an exact vertex.");
                    }
                    edgeEnumerator.MoveToEdge(path.Edge);
                    var edge = edgeEnumerator.Current;
                    var edgeProfile = coder.Router.Db.EdgeProfiles.Get(edge.Data.Profile);

                    var matchScore = Score.New(Score.MATCH_ARC, "Metric indicating a match with fow, frc etc...",
                        profile.Match(edgeProfile, coder.Router.Db.EdgeMeta.Get(edge.Data.MetaId), fow, frc), 2);
                    if (matchScore.Value > 0)
                    { // ok, there is a match.
                      // check bearing.

                        // get shape from location -> path.
                        var shape = location.Location.ShapePointsTo(coder.Router.Db, path.Vertex);
                        shape.Insert(0, locationOnNetwork);
                        shape.Add(coder.Router.Db.Network.GetVertex(path.Vertex));

                        var localBearing = BearingEncoder.EncodeBearing(shape, false);
                        var localBearingDiff = System.Math.Abs(Extensions.AngleSmallestDifference(localBearing, bearing));

                        var bearingScore = Score.New(Score.BEARING_DIFF, "Bearing difference score (0=1 & 180=0)", (1f - (localBearingDiff / 180f)) * 2, 2);
                        relevantEdges.Add(new CandidatePathSegment()
                        {
                            Score = location.Score * (matchScore + bearingScore),
                            Location = location.Location,
                            Path = path
                        });
                    }
                }
            }
            return relevantEdges;
        }

        /// <summary>
        /// Calculates a route between the two given vertices.
        /// </summary>
        public static CandidateRoute FindCandidateRoute(this Coder coder, CandidatePathSegment from, CandidatePathSegment to, FunctionalRoadClass minimum,
            bool invertTargetEdge = true)
        {
            var weightHandler = coder.Profile.Profile.DefaultWeightHandler(coder.Router);

            var directedEdgeFrom = from.Path.Edge;
            var directedEdgeTo = -to.Path.Edge;
            if (!invertTargetEdge)
            {
                directedEdgeTo = -directedEdgeTo;
            }

            var isFar = Itinero.LocalGeo.Coordinate.DistanceEstimateInMeter(from.Location.Location(), to.Location.Location()) > coder.Profile.MaxSearch / 2;

            EdgePath<float> path;
            if (!invertTargetEdge && to.Location.IsVertex() && to.Path.From != null &&
                to.Path.From.Vertex != Itinero.Constants.NO_VERTEX)
            {
                // White Paper Step 5: "The search is node based and will start at the start node of the first line
                // and will end at the end node of the last line."
                // The target line is an outgoing line of an intermediate LRP. A node based search may reach its start
                // node over any incoming line, including the reverse of the target line (a turn-back at the node).
                // An edge based search that has to end on the target line forbids that turn-back, so route to every
                // incoming line of the start node, keep the best and append the target line.
                path = coder.FindRouteToNodeThenLine(weightHandler, directedEdgeFrom, to.Path.From.Vertex, to.Path, isFar);
            }
            else if (!invertTargetEdge && !to.Location.IsVertex() && to.Path.From != null &&
                     to.Path.Edge != from.Path.Edge)
            {
                // White Paper Step 5, same rule for an intermediate LRP projected onto the middle of a line: the
                // target line is that line, so the node based search ends at its start node and then follows it to
                // the projection point. This allows a turn-back at the start node (a U-turn around the LRP).
                // When source and target lie on the same directed line the edge based search is kept.
                path = coder.FindRouteToNodeThenLine(weightHandler, directedEdgeFrom,
                    coder.StartVertexOf(to.Path.Edge), to.Path, isFar);
            }
            else
            {
                path = coder.TryCalculateRaw(weightHandler, directedEdgeFrom, directedEdgeTo, isFar);
            }

            // if no route is found, score is 0.
            if (path == null)
            {
                return new CandidateRoute()
                {
                    Route = null,
                    Score = Score.New(Score.CANDIDATE_ROUTE, "Candidate route quality.", 0, 1)
                };
            }

            var pathAsList = path.ToList();
            var edges = new List<long>();
            var vertices = new List<uint>();
            for(var i = 0; i < pathAsList.Count; i++)
            {
                vertices.Add(pathAsList[i].Vertex);
                if (i > 0)
                {
                    if (pathAsList[i].Edge != Itinero.Constants.NO_EDGE &&
                        pathAsList[i].Edge != -Itinero.Constants.NO_EDGE)
                    {
                        edges.Add(pathAsList[i].Edge);
                    }
                    else
                    {
                        var edgeEnumerator = coder.Router.Db.Network.GeometricGraph.Graph.GetEdgeEnumerator();
                        float best;
                        var edge = edgeEnumerator.FindBestEdge(weightHandler, vertices[vertices.Count - 2],
                            vertices[vertices.Count - 1], out best);
                        edges.Add(edge);
                    }
                }
            }

            var startLocation = from.Location;
            if (!from.Location.IsVertex())
            { // first vertex is virtual.
                vertices[0] = Itinero.Constants.NO_VERTEX;
            }
            else
            { // make sure routerpoint has same edge.
                startLocation = coder.Router.Db.CreateRouterPointForEdgeAndVertex(edges[0], vertices[0]);
            }

            var endLocation = to.Location;
            if (!to.Location.IsVertex())
            { // last vertex is virtual.
                vertices[vertices.Count - 1] = Itinero.Constants.NO_VERTEX;
            }
            else
            { // make sure routerpoint has the same edge.
                endLocation = coder.Router.Db.CreateRouterPointForEdgeAndVertex(edges[edges.Count - 1], vertices[vertices.Count - 1]);
            }            

            return new CandidateRoute()
            {
                Route = new ReferencedLine()
                {
                    Edges = edges.ToArray(),
                    Vertices = vertices.ToArray(),
                    StartLocation = startLocation,
                    EndLocation = endLocation
                },
                Score = Score.New(Score.CANDIDATE_ROUTE, "Candidate route quality.", 1, 1)
            };
        }

        /// <summary>
        /// Returns the vertex the given directed edge starts at.
        /// </summary>
        private static uint StartVertexOf(this Coder coder, long directedEdge)
        {
            var edge = coder.Router.Db.Network.GetEdge((uint)(Math.Abs(directedEdge) - 1));
            return directedEdge > 0 ? edge.From : edge.To;
        }

        /// <summary>
        /// Calculates the best route from the given directed edge to the given start node of the target line,
        /// arriving over any incoming line, and appends the target line. Returns null when there is no route.
        /// </summary>
        private static EdgePath<float> FindRouteToNodeThenLine(this Coder coder, WeightHandler<float> weightHandler,
            long directedEdgeFrom, uint node, EdgePath<float> targetLine, bool isFar)
        {
            var getFactor = coder.Router.GetDefaultGetFactor(coder.Profile.Profile);

            EdgePath<float> best = null;
            var edgeEnumerator = coder.Router.Db.Network.GetEdgeEnumerator(node);
            foreach (var edge in edgeEnumerator)
            {
                // only lines that can be traversed towards the node.
                var factor = getFactor(edge.Data.Profile);
                if (factor.Value <= 0 ||
                    !(factor.Direction == 0 || (factor.Direction == 1) == edge.DataInverted))
                {
                    continue;
                }

                var incoming = -edge.IdDirected();
                var path = coder.TryCalculateRaw(weightHandler, directedEdgeFrom, incoming, isFar);
                if (path != null && (best == null || path.Weight < best.Weight))
                {
                    best = path;
                }
            }

            if (best == null)
            {
                return null;
            }

            return new EdgePath<float>(targetLine.Vertex, best.Weight + targetLine.Weight, targetLine.Edge, best);
        }

        /// <summary>
        /// Calculates a route between two directed edges. Returns null when there is no route.
        /// </summary>
        private static EdgePath<float> TryCalculateRaw(this Coder coder, WeightHandler<float> weightHandler,
            long directedEdgeFrom, long directedEdgeTo, bool isFar)
        {
            if (!isFar)
            {
                var result = coder.Router.TryCalculateRaw(coder.Profile.Profile, weightHandler,
                    directedEdgeFrom, directedEdgeTo, coder.Profile.RoutingSettings);
                return result.IsError ? null : result.Value;
            }

            // the points are far apart, extend the search.
            try
            {
                coder.Profile.RoutingSettings.SetMaxSearch(coder.Profile.Profile.FullName, coder.Profile.MaxSearch * 4);
                var result = coder.Router.TryCalculateRaw(coder.Profile.Profile, weightHandler,
                    directedEdgeFrom, directedEdgeTo, coder.Profile.RoutingSettings);
                return result.IsError ? null : result.Value;
            }
            finally
            {
                coder.Profile.RoutingSettings.SetMaxSearch(coder.Profile.Profile.FullName, coder.Profile.MaxSearch);
            }
        }
    }
}