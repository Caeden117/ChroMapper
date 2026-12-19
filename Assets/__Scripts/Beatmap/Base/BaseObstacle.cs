using System;
using Beatmap.Base.Customs;
using Beatmap.Enums;
using Beatmap.Helper;
using Beatmap.Shared;
using Beatmap.V2;
using Beatmap.V3;
using LiteNetLib.Utils;
using SimpleJSON;
using UnityEngine;

namespace Beatmap.Base
{
    public class BaseObstacle : BaseGrid, ICustomDataObstacle
    {
        public override void Serialize(NetDataWriter writer)
        {
            writer.Put(Type);
            writer.Put(Duration);
            writer.Put(Width);
            writer.Put(Height);
            base.Serialize(writer);
        }

        public override void Deserialize(NetDataReader reader)
        {
            Type = reader.GetInt();
            Duration = reader.GetFloat();
            Width = reader.GetInt();
            Height = reader.GetInt();
            base.Deserialize(reader);
        }

        private const float mappingExtensionsStartHeightMultiplier = 1.35f;
        private const float mappingExtensionsUnitsToFullHeightWall = 1000 / 3.5f;

        public BaseObstacle()
        {
        }

        private BaseObstacle(BaseObstacle other)
        {
            JsonTime = other.JsonTime;
            PosX = other.PosX;
            InternalPosY = other.PosY;
            InternalType = other.Type;
            Duration = other.Duration;
            Width = other.Width;
            Height = other.Height;
            Rotation = other.Rotation;
            CustomData = other.SaveCustom().Clone();
            CustomFake = other.CustomFake;
        }

        // Used for node editor
        public BaseObstacle(JSONNode node) : this(BeatmapFactory.Obstacle(node)) { }

        public override ObjectType ObjectType { get; set; } = ObjectType.Obstacle;

        private int InternalType;
        private int InternalHeight;
        private int InternalPosY;

        public override int PosY
        {
            get => InternalPosY;
            set
            {
                InternalPosY = value;

                // set the v2 type to the closest matching base.
                InternalType = value >= 2 ? (int)ObstacleType.Crouch : (int)ObstacleType.Full;
            }
        }

        // v2 property which sets the v3 properties to match
        public int Type
        {
            get => InternalType;
            set
            {
                InternalType = value;
                switch (value)
                {
                    case (int)ObstacleType.Crouch:
                        InternalPosY = (int)GridY.Top;
                        InternalHeight = (int)ObstacleHeight.Crouch;
                        break;
                    default:
                        InternalPosY = (int)GridY.Base;
                        InternalHeight = (int)ObstacleHeight.Full;
                        break;
                }
            }
        }

        public int Height
        {
            get => InternalHeight;
            set => InternalHeight = value;
        }

        private float duration;

        public float Duration
        {
            get => duration;
            set
            {
                duration = value;
                RecomputeDurationSongBpm();
            }
        }

        private float? durationSongBpm;
        public float DurationSongBpmTime => (float)durationSongBpm;
        public int Width { get; set; }

        public override float DespawnSongBpmTime => SongBpmTime + DurationSongBpmTime + HalfJumpDuration;

        public virtual JSONNode CustomSize { get; set; }

        // Noodle "scale" is a visual root scale (axes default to 1), distinct from
        // "size" which sets w/h dims. V2 "_scale" works differently and does not affect this.
        public Vector3 CustomVisualScale { get; private set; } = Vector3.one;

        public string CustomKeySize =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeySize,
                3 or 4 => V3Obstacle.CustomKeySize
            };

        public override string CustomKeyColor =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyColor,
                3 or 4 => V3Obstacle.CustomKeyColor
            };

        public override string CustomKeyTrack =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyTrack,
                3 or 4 => V3Obstacle.CustomKeyTrack
            };

        public override string CustomKeyAnimation =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyAnimation,
                3 or 4 => V3Obstacle.CustomKeyAnimation
            };

        public override string CustomKeyCoordinate =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyCoordinate,
                3 or 4 => V3Obstacle.CustomKeyCoordinate
            };

        public override string CustomKeyWorldRotation =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyWorldRotation,
                3 or 4 => V3Obstacle.CustomKeyWorldRotation
            };

        public override string CustomKeyLocalRotation =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyLocalRotation,
                3 or 4 => V3Obstacle.CustomKeyLocalRotation
            };

        public override string CustomKeySpawnEffect =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeySpawnEffect,
                3 or 4 => V3Obstacle.CustomKeySpawnEffect
            };

        public override string CustomKeyNoteJumpMovementSpeed =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyNoteJumpMovementSpeed,
                3 or 4 => V3Obstacle.CustomKeyNoteJumpMovementSpeed
            };

        public override string CustomKeyNoteJumpStartBeatOffset =>
            Settings.Instance.MapVersion switch
            {
                2 => V2Obstacle.CustomKeyNoteJumpStartBeatOffset,
                3 or 4 => V3Obstacle.CustomKeyNoteJumpStartBeatOffset
            };


        public override bool IsChroma() =>
            CustomData != null && CustomData.HasKey(CustomKeyColor) && CustomData[CustomKeyColor].IsArray;

        public override bool IsNoodleExtensions() =>
            CustomData != null
            && ((CustomData.HasKey("uninteractable") && CustomData["uninteractable"].IsBoolean)
                || (CustomData.HasKey(CustomKeyLocalRotation) && CustomData[CustomKeyLocalRotation].IsArray)
                || (CustomData.HasKey(CustomKeyNoteJumpMovementSpeed)
                    && CustomData[CustomKeyNoteJumpMovementSpeed].IsNumber)
                || (CustomData.HasKey(CustomKeyNoteJumpStartBeatOffset)
                    && CustomData[CustomKeyNoteJumpStartBeatOffset].IsNumber)
                || (CustomData.HasKey(CustomKeyCoordinate) && CustomData[CustomKeyCoordinate].IsArray)
                || (CustomData.HasKey(CustomKeyWorldRotation)
                    && (CustomData[CustomKeyWorldRotation].IsArray || CustomData[CustomKeyWorldRotation].IsNumber))
                || (CustomData.HasKey(CustomKeySize) && CustomData[CustomKeySize].IsArray));

        public override bool IsMappingExtensions() => IsMappingExtensions(allowV4UpperWallsInV3: false);

        public bool IsMappingExtensions(bool allowV4UpperWallsInV3)
        {
            var vanillaYLimit = Settings.Instance.MapVersion == 4 ? 4 : 2;
            var hasUnsupportedPosY = PosY < 0 || PosY > vanillaYLimit;
            if (allowV4UpperWallsInV3
                && Settings.Instance.MapVersion == 3
                && PosY is 3 or 4)
            {
                hasUnsupportedPosY = false;
            }

            return PosX <= -1000
                || PosX >= 1000
                || hasUnsupportedPosY
                || Width <= -1000
                || Width >= 1000
                || Height <= -1000
                || Height > 5
                || Type > 1
                || (Settings.Instance.MapVersion == 2 && (PosX < 0 || PosX > 3));
        }

        // MappingExtensionsWallEncodingTriggersMigrationPrompt covers every legacy wall encoding while excluding
        // existing Noodle walls and BeatToTheFuture's raw V3 y=3/4 lanes from the obsolete-mod migration.
        public bool IsMappingExtensionsWallForMigration()
            => !IsNoodleExtensions()
                && (Type > 1 || IsMappingExtensions(allowV4UpperWallsInV3: true));

        protected override bool IsConflictingWithObjectAtSameTime(BaseObject other, bool deletion = false)
        {
            if (other is BaseObstacle obstacle)
            {
                SaveCustom();
                obstacle.SaveCustom();
                if (IsNoodleExtensions() || obstacle.IsNoodleExtensions())
                    return ToJson().ToString() == other.ToJson().ToString();
                return PosX == obstacle.PosX
                    && PosY == obstacle.PosY
                    && Width == obstacle.Width
                    && Height == obstacle.Height
                    && Rotation == obstacle.Rotation;
            }

            return false;
        }

        public override void Apply(BaseObject originalData)
        {
            base.Apply(originalData);

            if (originalData is BaseObstacle obstacle)
            {
                Duration = obstacle.Duration;
                Width = obstacle.Width;
                InternalPosY = obstacle.PosY;
                InternalHeight = obstacle.Height;
                InternalType = obstacle.Type;
            }
        }

        public ObstacleBounds GetShape()
        {
            var position = PosX - 2f; //Line index
            var songContainer = BeatSaberSongContainer.Instance;
            var majorVersion = songContainer.Map.MajorVersion;
            var supportsV4UpperWalls = majorVersion == 4
                || (majorVersion == 3
                    && (songContainer.MapDifficultyInfo.CustomRequirements.Contains("BeatToTheFuture")
                        || songContainer.MapDifficultyInfo.CustomSuggestions.Contains("BeatToTheFuture")));
            var vanillaYLimit = supportsV4UpperWalls ? 4 : 2;
            var clampedY = Mathf.Clamp(PosY, 0, vanillaYLimit);
            float startHeight = clampedY;
            float height = Mathf.Min(Height, 5 - clampedY);
            float width = Width;

            // ME

            if (Width >= 1000) width = ((float)Width - 1000) / 1000;
            if (PosX >= 1000)
                position = (((float)PosX - 1000) / 1000f) - 2f;
            else if (PosX <= -1000) position = ((float)PosX - 1000) / 1000f;

            if (Type > 1 && Type < 1000)
            {
                startHeight = Type / (750 / 3.5f); //start height 750 == standard wall height
                height = 3.5f;
            }
            else if (Type >= 1000 && Type <= 4000)
            {
                startHeight = 0; //start height = floor
                height = ((float)Type - 1000)
                    / mappingExtensionsUnitsToFullHeightWall; //1000 = no height, 2000 = full height
            }
            else if (Type > 4000)
            {
                float modifiedType = Type - 4001;
                startHeight = modifiedType
                    % 1000
                    / mappingExtensionsUnitsToFullHeightWall
                    * mappingExtensionsStartHeightMultiplier;
                height = modifiedType / 1000 / mappingExtensionsUnitsToFullHeightWall;
            }

            // NE

            //Just look at the difference in code complexity for Mapping Extensions support and Noodle Extensions support.
            //Hot damn.
            if (CustomData == null) return new ObstacleBounds(width, height, position, startHeight);
            var customCoordinate = CustomCoordinate;
            if (customCoordinate != null && customCoordinate.IsArray)
            {
                if (customCoordinate[0].IsNumber) position = customCoordinate[0];
                if (customCoordinate[1].IsNumber) startHeight = customCoordinate[1];
            }

            var customSize = CustomSize;
            if (customSize != null && customSize.IsArray)
            {
                if (customSize[0].IsNumber) width = customSize[0];
                if (customSize[1].IsNumber) height = customSize[1];
            }

            return new ObstacleBounds(width, height, position, startHeight);
        }

        public override void RecomputeSongBpmTime()
        {
            base.RecomputeSongBpmTime();
            RecomputeDurationSongBpm();
        }

        private void RecomputeDurationSongBpm() =>
            durationSongBpm = Map?.JsonTimeToSongBpmTime(JsonTime + duration) - songBpmTime;

        protected void InferType() =>
            InternalType = PosY switch
            {
                (int)GridY.Base when Height is (int)ObstacleHeight.Full => (int)ObstacleType.Full,
                (int)GridY.Top when Height is (int)ObstacleHeight.Crouch => (int)ObstacleType.Crouch,
                _ => Type
            };

        protected override void ParseCustom()
        {
            base.ParseCustom();
            if (CustomData == null) return;

            if (CustomData.HasKey(CustomKeySize))
            {
                CustomSize = CustomData[CustomKeySize];
            }
            else
            {
                CustomSize = null;
            }

            CustomVisualScale = Vector3.one;
            if (CustomData["scale"] is JSONArray arr)
            {
                CustomVisualScale = new Vector3(
                    arr.Count > 0 && arr[0].IsNumber ? arr[0].AsFloat : 1f,
                    arr.Count > 1 && arr[1].IsNumber ? arr[1].AsFloat : 1f,
                    arr.Count > 2 && arr[2].IsNumber ? arr[2].AsFloat : 1f);
            }
        }

        protected internal override JSONNode SaveCustom()
        {
            var node = base.SaveCustom();
            if (CustomSize != null)
            {
                node[CustomKeySize] = CustomSize;
            }
            else
            {
                node.Remove(CustomKeySize);
            }

            SetCustomData(node);
            return node;
        }

        public override int CompareTo(BaseObject other)
        {
            var comparison = base.CompareTo(other);

            // Early return if we're comparing against a different object type
            if (other is not BaseObstacle obstacle) return comparison;

            // Compare by X pos if times match
            if (comparison == 0) comparison = PosX.CompareTo(obstacle.PosX);

            // Compare by Y pos if X pos match
            if (comparison == 0) comparison = PosY.CompareTo(obstacle.PosY);

            // Compare by type if Y pos match
            if (comparison == 0) comparison = Type.CompareTo(obstacle.Type);

            // Compare by duration if type match
            if (comparison == 0) comparison = Duration.CompareTo(obstacle.Duration);

            // Compare by width if duration match
            if (comparison == 0) comparison = Width.CompareTo(obstacle.Width);

            // Compare by height if duration match
            if (comparison == 0) comparison = Height.CompareTo(obstacle.Height);

            // genuinely why is the comment needed?
            if (comparison == 0) comparison = Rotation.CompareTo(obstacle.Rotation);

            // All matching vanilla properties so compare custom data as a final check
            if (comparison == 0)
                comparison = string.Compare(
                    CustomData?.ToString(),
                    obstacle.CustomData?.ToString(),
                    StringComparison.Ordinal);

            return comparison;
        }

        public override JSONNode ToJson() =>
            Settings.Instance.MapVersion switch
            {
                3 or 4 => V3Obstacle.ToJson(this),
                2 => V2Obstacle.ToJson(this)
            };

        public override BaseItem Clone()
        {
            var obstacle = new BaseObstacle(this);
            obstacle.ParseCustom();
            return obstacle;
        }
    }
}
