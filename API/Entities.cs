namespace SaberChat.API
{
    public enum EntityShape : byte
    {
        Cube = 0,
        Sphere = 1
    }

    public readonly struct Vec3
    {
        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static Vec3 Zero => new Vec3(0f, 0f, 0f);
        public static Vec3 One => new Vec3(1f, 1f, 1f);
    }

    public readonly struct Quat
    {
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float W { get; }

        public Quat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public static Quat Identity => new Quat(0f, 0f, 0f, 1f);
    }

    public readonly struct ColorRgb
    {
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }

        public ColorRgb(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }
    }

    public readonly struct EntityTransform
    {
        public Vec3 Position { get; }
        public Quat Rotation { get; }
        public Vec3 Scale { get; }

        public EntityTransform(Vec3 position, Quat rotation, Vec3 scale)
        {
            Position = position;
            Rotation = rotation;
            Scale = scale;
        }
    }

    public readonly struct EntitySpec
    {
        private readonly string label;

        public EntityShape Shape { get; }
        public EntityTransform Transform { get; }
        public ColorRgb Color { get; }
        public string Label => label ?? string.Empty;
        public bool Interactable { get; }

        public EntitySpec(EntityShape shape, EntityTransform transform, ColorRgb color,
            string label = "", bool interactable = false)
        {
            Shape = shape;
            Transform = transform;
            Color = color;
            this.label = label ?? string.Empty;
            Interactable = interactable;
        }
    }

    public readonly struct EntitySnapshot
    {
        private readonly string ownerPluginId;
        private readonly string label;

        public uint Id { get; }
        public uint RoomId { get; }
        public string OwnerPluginId => ownerPluginId ?? string.Empty;
        public EntityShape Shape { get; }
        public EntityTransform Transform { get; }
        public ColorRgb Color { get; }
        public string Label => label ?? string.Empty;
        public bool Interactable { get; }

        public EntitySnapshot(uint id, uint roomId, string ownerPluginId, EntityShape shape,
            EntityTransform transform, ColorRgb color, string label, bool interactable)
        {
            Id = id;
            RoomId = roomId;
            this.ownerPluginId = ownerPluginId ?? string.Empty;
            Shape = shape;
            Transform = transform;
            Color = color;
            this.label = label ?? string.Empty;
            Interactable = interactable;
        }
    }
}
