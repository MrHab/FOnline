using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Shared species portraits for lair markers on every map surface.</summary>
    public static class RoaLairIconCatalog
    {
        private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();
        private static readonly string[] Kinds =
            { "raider", "dustling", "listener", "rykhlyak", "mourner", "fold", "burned", "lantern", "gari" };

        public static void Preload()
        {
            foreach (string kind in Kinds) Sprite(kind);
        }

        public static string Kind(string speciesId)
        {
            string id = (speciesId ?? string.Empty).ToLowerInvariant();
            if (id.Contains("raider")) return "raider";
            if (id.Contains("dust")) return "dustling";
            if (id.Contains("listener")) return "listener";
            if (id.Contains("rykh")) return "rykhlyak";
            if (id.Contains("mourner")) return "mourner";
            if (id.Contains("fold")) return "fold";
            if (id.Contains("burned")) return "burned";
            if (id.Contains("lantern")) return "lantern";
            return "gari";
        }

        public static Texture2D Texture(string speciesId)
        {
            string kind = Kind(speciesId);
            if (!Textures.TryGetValue(kind, out Texture2D texture))
            {
                string folder = kind == "gari" || kind == "dustling" || kind == "listener"
                    ? "Hunting" : "Lairs";
                texture = Resources.Load<Texture2D>("RealmUi/" + folder + "/" + kind);
                // Assets generated while the Editor is open may still be importing.
                // Do not remember a miss forever; the next refresh can pick it up.
                if (texture != null) Textures[kind] = texture;
            }
            return texture;
        }

        public static Sprite Sprite(string speciesId)
        {
            string kind = Kind(speciesId);
            if (Sprites.TryGetValue(kind, out Sprite sprite)) return sprite;
            Texture2D texture = Texture(speciesId);
            if (texture == null) return null;
            sprite = UnityEngine.Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                new Vector2(0.5f, 0.5f), 100f);
            Sprites[kind] = sprite;
            return sprite;
        }
    }
}
