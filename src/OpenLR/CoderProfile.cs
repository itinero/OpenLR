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
using Itinero.Attributes;
using Itinero.Profiles;
using OpenLR.Matching;
using OpenLR.Model;
using System;

namespace OpenLR
{
    /// <summary>
    /// A profile that can be used by the coder to implmenent network-specifics.
    /// </summary>
    public abstract class CoderProfile
    {
        private readonly Profile _profile;
        private readonly float _scoreThreshold;
        private readonly float _maxSearch;
        private readonly RoutingSettings<float> _routingSettings;

        /// <summary>
        /// Creates a new coder profile.
        /// </summary>
        public CoderProfile(Profile profile, float scoreThreshold, float maxSearch, float aggressiveFactor = 100)
        {
            if (profile == null) { throw new ArgumentNullException("profile"); }

            _profile = profile;
            _scoreThreshold = scoreThreshold;
            _maxSearch = maxSearch;

            this.AggressiveFactor = aggressiveFactor;
            this.MaxSettles = 65536;

            _routingSettings = new RoutingSettings<float>();
            _routingSettings.SetMaxSearch(profile.FullName, _maxSearch);
        }

        /// <summary>
        /// Gets the get factor function.
        /// </summary>
        public Profile Profile
        {
            get
            {
                return _profile;
            }
        }

        /// <summary>
        /// Gets the score threshold.
        /// </summary>
        public float ScoreThreshold
        {
            get
            {
                return _scoreThreshold;
            }
        }

        /// <summary>
        /// Gets or sets the max resolve distance in meters.
        /// </summary>

        public float MaxResolveDistance { get; set; } = 200;

        /// <summary>
        /// Gets or sets whether the decoder also projects the LRP coordinate onto nearby lines when candidate nodes
        /// are found (White Paper 12.1, Step 3: "The direct search of lines using a projection point may also be
        /// executed even if candidate nodes are found."). Default false keeps the original behaviour.
        /// </summary>
        public bool UseProjectionCandidates { get; set; } = false;

        /// <summary>
        /// Gets the maximum search (time or distance depending on used profile).
        /// </summary>
        public float MaxSearch
        {
            get
            {
                return _maxSearch;
            }
        }
        
        /// <summary>
        /// Gets the routing settings.
        /// </summary>
        public RoutingSettings<float> RoutingSettings
        {
            get
            {
                return _routingSettings; 
            }
        }

        /// <summary>
        /// Gets the aggressive factor.
        /// </summary>
        public float AggressiveFactor { get; set; }

        /// <summary>
        /// Returns true if this profile has aggressive settings.
        /// </summary>
        public bool HasAggressiveSettings => this.AggressiveFactor > 1;
        
        /// <summary>
        /// Gets the routing settings.
        /// </summary>
        public RoutingSettings<float> AggressiveRoutingSettings
        {
            get
            {
                var routingSettings = new RoutingSettings<float>();
                routingSettings.SetMaxSearch(_profile.Name, _maxSearch * this.AggressiveFactor);

                return routingSettings;
            }
        }

        /// <summary>
        /// Gets the max settles.
        /// </summary>
        public int MaxSettles { get; internal set; }

        /// <summary>
        /// Matches nwb/fow.
        /// </summary>
        public virtual float Match(IAttributeCollection attributes, FormOfWay fow, FunctionalRoadClass frc)
        {
            FormOfWay actualFow;
            FunctionalRoadClass actualFrc;
            if (this.Extract(attributes, out actualFrc, out actualFow))
            { // a mapping was found. match and score.
                return MatchScoring.MatchAndScore(frc, fow, actualFrc, actualFow);
            }
            return 0;
        }

        /// <summary>
        /// Matches nwb/fow using the edge profile and the edge meta data (White Paper 12.1, Step 3 and 4: rate the
        /// candidate line by functional road class and form of way). Networks that keep FRC/FoW in the meta data
        /// can override this. The default ignores the meta data and calls <see cref="Match(IAttributeCollection, FormOfWay, FunctionalRoadClass)"/>.
        /// </summary>
        public virtual float Match(IAttributeCollection attributes, IAttributeCollection metaAttributes, FormOfWay fow, FunctionalRoadClass frc)
        {
            return this.Match(attributes, fow, frc);
        }

        /// <summary>
        /// Tries to extract fow/frc from the given attributes.
        /// </summary>
        public abstract bool Extract(IAttributeCollection tags, out FunctionalRoadClass frc, out FormOfWay fow);
    }
}