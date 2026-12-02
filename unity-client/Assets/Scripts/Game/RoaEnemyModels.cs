using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Соответствие ключа модели существа и файла GLB, плюс поправка разворота.
    ///
    /// Карта путей — из MODEL_URLS в 02a_materials_static_models.js:740.
    /// Таблица «передних осей» — из MODEL_FORWARD_AXIS_BY_KEY,
    /// 00a_actor_facing.js:6.
    /// </summary>
    public static class RoaEnemyModels
    {
        private static int _skinImports;
        private static SkinWeights _previousSkinWeights;

        /// <summary>
        /// glTFast truncates weights during Load according to global quality.
        /// Preserve authored influences during shared asynchronous imports;
        /// renderers choose their own skin quality after loading.
        /// </summary>
        public static async Task<bool> LoadAuthoredSkin(GltfImport import, string url, ImportSettings settings)
        {
            if (_skinImports++ == 0) _previousSkinWeights = QualitySettings.skinWeights;
            QualitySettings.skinWeights = SkinWeights.Unlimited;
            try { return await import.Load(url, settings); }
            finally
            {
                if (--_skinImports == 0 && QualitySettings.skinWeights == SkinWeights.Unlimited)
                    QualitySettings.skinWeights = _previousSkinWeights;
            }
        }

        private const string Wasteland = "/assets/models/wasteland/";

        private static readonly Dictionary<string, string> Urls = new Dictionary<string, string>
        {
            { "traderNpc", Wasteland + "trader_npc.glb" },
            { "caravanMerchant", Wasteland + "npc_caravan_trader.glb" },
            { "caravanGuard", Wasteland + "npc_caravan_guard.glb" },
            { "klimPatrolGuard", Wasteland + "npc_klim_guard.glb" },
            { "wastelandSettler", Wasteland + "npc_wasteland_settler.glb" },
            { "enemyRaider", Wasteland + "npc_raider.glb" },
            { "enemyGhoul", Wasteland + "npc_ghoul.glb" },
            { "enemySuperMutant", Wasteland + "npc_super_mutant.glb" },
            { "enemyAshWolf", Wasteland + "npc_ash_wolf.glb" },
            { "enemyRadscorpion", Wasteland + "npc_radscorpion.glb" },
            { "enemyMutantAnt", Wasteland + "npc_mutant_ant.glb" },
            { "enemyGecko", Wasteland + "npc_gecko.glb" },
            { "enemyFireGecko", Wasteland + "npc_fire_gecko.glb" },
            { "kromkaBurned", Wasteland + "npc_kromka_burned.glb" },
            { "kromkaFold", Wasteland + "npc_kromka_fold.glb" },
            { "kromkaGari", Wasteland + "npc_kromka_gari.glb" },
            { "kromkaRykhlyak", Wasteland + "npc_kromka_rykhlyak.glb" },
            { "kromkaDustling", Wasteland + "npc_kromka_dustling.glb" },
            { "kromkaListener", Wasteland + "npc_kromka_listener.glb" },
            { "kromkaMourner", Wasteland + "npc_kromka_mourner.glb" },
            { "kromkaLantern", Wasteland + "npc_lantern_cow.glb" },
            { "kromkaRat", Wasteland + "npc_rat.glb" },
        };

        /// <summary>
        /// Соответствие визуала ключу модели для строк, где сервер прислал
        /// species/visual без modelKey. MODEL_KEY_BY_VISUAL, 00a_actor_facing.js:23.
        /// </summary>
        private static readonly Dictionary<string, string> ByVisual = new Dictionary<string, string>
        {
            { "raider", "enemyRaider" },
            { "ghoul", "enemyGhoul" },
            { "mutant", "enemySuperMutant" },
            { "supermutant", "enemySuperMutant" },
            { "wolf", "enemyAshWolf" },
            { "ashwolf", "enemyAshWolf" },
            { "radscorpion", "enemyRadscorpion" },
            { "mutantant", "enemyMutantAnt" },
            { "gecko", "enemyGecko" },
            { "firegecko", "enemyFireGecko" },
            { "burned", "kromkaBurned" },
            { "fold", "kromkaFold" },
            { "gari", "kromkaGari" },
            { "rykhlyak", "kromkaRykhlyak" },
            { "dustling", "kromkaDustling" },
            { "listener", "kromkaListener" },
            { "mourner", "kromkaMourner" },
            { "lantern", "kromkaLantern" },
            { "rat", "kromkaRat" },
        };

        private static readonly Dictionary<string, string> CanonicalLegacy = new Dictionary<string, string>
        {
            { "enemyGhoul", "kromkaBurned" },
            { "enemySuperMutant", "kromkaFold" },
            { "enemyAshWolf", "kromkaGari" },
            { "enemyRadscorpion", "kromkaRykhlyak" },
            { "enemyMutantAnt", "kromkaDustling" },
            { "enemyGecko", "kromkaListener" },
            { "enemyFireGecko", "kromkaMourner" }
        };

        /// <summary>Путь к модели, либо пусто если ключ неизвестен.</summary>
        public static string Url(string modelKey)
        {
            string published = World.RoaLairModels.CreatureUrl(modelKey);
            if (!string.IsNullOrEmpty(published)) return published;
            string url;
            return Urls.TryGetValue(modelKey ?? string.Empty, out url) ? url : string.Empty;
        }

        /// <summary>
        /// Модели радскорпиона и муравья экспортированы с обратной осью и после
        /// импорта смотрят назад — им нужен доворот на 180° (замер: спиной к
        /// цели при нулевом довороте). Остальные существа, супермутанты и люди
        /// смотрят вперёд по Atan2(vx,vz) направления движения без доворота, как
        /// игрок на той же humanoid-базе.
        /// </summary>
        private static readonly HashSet<string> FacingHalfTurn = new HashSet<string>
        {
            "enemyRadscorpion", "enemyMutantAnt"
        };

        /// <summary>
        /// Существа, чей GLB сам и есть облик: поверх него не кладётся
        /// зомби-заглушка PolygonApocalypse из каталога.
        /// </summary>
        private static readonly HashSet<string> OwnVisual = new HashSet<string>
        {
            "kromkaBurned", "kromkaFold", "kromkaListener", "kromkaMourner",
            "kromkaLantern", "kromkaGari", "kromkaDustling", "kromkaRykhlyak", "kromkaRat"
        };

        public static bool OwnsVisual(string modelKey) =>
            OwnVisual.Contains(modelKey ?? string.Empty);

        /// <summary>Сохраняет авторские влияния скина без изменения масштаба GLB.</summary>
        public static void RestoreApprovedScale(string modelKey, Transform model)
        {
            if (model == null) return;
            // Authored skins use up to four influences. Auto inherited the
            // Medium/mobile two-bone setting and changed joints/foot contact.
            // Preserve the authored skin independently of lighting quality.
            foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skin.quality = SkinQuality.Bone4;

        }

        /// <summary>Доворот модели в градусах.</summary>
        public static float YawOffset(string modelKey)
        {
            return FacingHalfTurn.Contains(modelKey ?? string.Empty) ? 180f : 0f;
        }

        /// <summary>
        /// Люди используют те же шесть 65-костных баз, внешность и экипировку,
        /// что игроки. Старые wasteland GLB для них были статичными коробочными
        /// фигурами без skin; web-клиент также заменяет их unified humanoid.
        /// </summary>
        public static bool IsUnifiedHumanoid(string modelKey, string visual, string species)
        {
            string resolved = ResolveKey(modelKey, visual, species);
            return resolved == "traderNpc"
                || resolved == "caravanMerchant"
                || resolved == "caravanGuard"
                || resolved == "klimPatrolGuard"
                || resolved == "wastelandSettler"
                || resolved == "enemyRaider";
        }

        /// <summary>
        /// Подобрать ключ модели: сначала явный modelKey, затем визуал или вид.
        /// </summary>
        public static string ResolveKey(string modelKey, string visual, string species)
        {
            string canonical;
            if (!string.IsNullOrEmpty(modelKey) && CanonicalLegacy.TryGetValue(modelKey, out canonical))
                return canonical;
            if (!string.IsNullOrEmpty(modelKey) && Urls.ContainsKey(modelKey)) return modelKey;

            string key = Normalize(visual);
            string resolved;
            if (ByVisual.TryGetValue(key, out resolved)) return CanonicalLegacy.TryGetValue(resolved,out canonical)?canonical:resolved;

            key = Normalize(species);
            if (ByVisual.TryGetValue(key, out resolved)) return CanonicalLegacy.TryGetValue(resolved,out canonical)?canonical:resolved;

            return modelKey ?? string.Empty;
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            var chars = new List<char>(value.Length);
            foreach (char c in value)
                if (char.IsLetterOrDigit(c)) chars.Add(char.ToLowerInvariant(c));

            return new string(chars.ToArray());
        }
    }
}
