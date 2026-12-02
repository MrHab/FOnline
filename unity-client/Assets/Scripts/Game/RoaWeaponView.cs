using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Оружие в руках: монтирование по позе хвата, сведение ствола на курсор
    /// и доворот корпуса по остатку.
    ///
    /// Портирует mountApprovedWeapon(), applyApprovedWeaponAimConvergence()
    /// и rotateApprovedTorsoTowardAim() из 04d_approved_humanoid_assets_runtime.js.
    ///
    /// Порядок важен и повторяет оригинал: сначала оружие ставится в кисть,
    /// затем ствол доворачивается к курсору в пределах ±0.35 рад, остаток
    /// забирает корпус (±1.2 рад на три позвонка), после чего оружие ставится
    /// заново — рука уехала вместе с корпусом, и остаток уже укладывается.
    /// </summary>
    public sealed partial class RoaWeaponView
    {
        /// <summary>Смещение сокета хвата от узла крепления. APPROVED_ASSAULT_PRIMARY_SOCKET, 04d:84.</summary>
        internal static readonly Vector3 PrimarySocketOffset = new Vector3(0.03f, -0.02f, 0.025f);

        /// <summary>Предел выкручивания оружия в кисти, рад. 04d:1228.</summary>
        private const float WeaponAimLimit = 0.35f;

        /// <summary>Предел доворота корпуса, рад. APPROVED_TORSO_AIM_LIMIT, 04d:1255.</summary>
        private const float TorsoAimLimit = 1.2f;

        /// <summary>Ствол короче этого не даёт устойчивого направления, м.</summary>
        private const float MinBarrelLength = 0.05f;

        /// <summary>Ближе этого к стволу курсор не задаёт осмысленного направления, м.</summary>
        private const float MinAimDistance = 0.35f;

        /// <summary>
        /// «Поднятое положение» (high-ready): непрерывный щуп вдоль ствола
        /// от рукояти до этой дистанции. Тонкая геометрия между точками не теряется.
        /// </summary>
        private const float ObstructionDistance = 0.95f;

        /// <summary>Радиус щупа, м. Совпадает с проверкой движения игрока.</summary>
        private const float ObstructionRadius = 0.18f;

        /// <summary>Насколько ствол поднимается при полном упоре, рад.</summary>
        private const float ReadyRaiseAngle = 1.05f;

        /// <summary>Скорости входа в high-ready и возврата, 1/с.</summary>
        private const float ObstructionRaiseRate = 15f;
        private const float ObstructionReleaseRate = 8f;

        /// <summary>
        /// После этой глубины упора выстрел уже физически не помещается между
        /// кистью и препятствием. Небольшое касание у конца щупа только начинает
        /// high-ready и не должно блокировать огонь слишком рано.
        /// </summary>
        public const float FireBlockThreshold = 0.34f;

        private const float ContactBumpSeconds = 0.18f;
        private const float ContactBumpAngle = 0.13f;

        /// <summary>Момент максимального импульса и полная длина отдачи огнестрела.</summary>
        public const float RecoilPeakSeconds = 0.045f;
        public const float RecoilDurationSeconds = 0.30f;

        private static readonly Collider[] ProbeHits = new Collider[8];
        private static readonly RaycastHit[] ProbeCastHits = new RaycastHit[16];

        private float _obstructedBlend;
        private float _contactBumpStartedAt = -100f;
        private float _recoilStartedAt = -100f;
        // Пистолет и револьвер: толчок выстрела короче и резче, чем у двуручного.
        private bool _shortGun;
        private float _recoilSide = 1f;

        /// <summary>Насколько ствол поднят из-за препятствия, 0..1. Для диагностики.</summary>
        public float ObstructedBlend { get { return _obstructedBlend; } }

        /// <summary>Короткая процедурная отдача от попытки выстрела в упор.</summary>
        public float ContactBumpWeight
        {
            get { return ContactBumpEnvelope(Time.time - _contactBumpStartedAt); }
        }

        /// <summary>Текущий импульс обычного выстрела, 0..1. Для диагностики.</summary>
        public float RecoilWeight
        {
            get { return RecoilEnvelope(Time.time - _recoilStartedAt); }
        }

        public static bool BlocksFire(string weaponId, float primaryObstruction,
                                      float offhandObstruction = 0f)
        {
            return IsFirearm(weaponId)
                && Mathf.Max(primaryObstruction, offhandObstruction) >= FireBlockThreshold;
        }

        /// <summary>FPS-независимая огибающая контактного толчка, 0..1.</summary>
        public static float ContactBumpEnvelope(float elapsed)
        {
            if (elapsed < 0f || elapsed >= ContactBumpSeconds) return 0f;
            float phase = elapsed / ContactBumpSeconds;
            return Mathf.Sin(phase * Mathf.PI);
        }

        /// <summary>
        /// Быстрый толчок назад и более мягкое возвращение. Огибающая не зависит
        /// от FPS, поэтому одиночный выстрел одинаково читается на 30 и 144 кадрах.
        /// </summary>
        public static float RecoilEnvelope(float elapsed)
        {
            if (elapsed < 0f || elapsed >= RecoilDurationSeconds) return 0f;
            if (elapsed <= RecoilPeakSeconds)
            {
                float rise = Mathf.Clamp01(elapsed / RecoilPeakSeconds);
                return rise * rise * (3f - 2f * rise);
            }

            float fall = Mathf.Clamp01((elapsed - RecoilPeakSeconds)
                / (RecoilDurationSeconds - RecoilPeakSeconds));
            fall = fall * fall * (3f - 2f * fall);
            return 1f - fall;
        }

        /// <summary>
        /// Проиграть атаку оружия без замены клипа ног: ближний бой запускает
        /// существующий замах, огнестрел — короткую процедурную отдачу корпуса.
        /// </summary>
        /// <summary>
        /// Оружие просто в кисти: руки ведёт клип действия (рубка, еда, ящик),
        /// стойка, прицел и IK рук не применяются.
        /// </summary>
        public void ApplyHeld()
        {
            HoldRight = default;
            HoldLeft = default;
            if (!Ready || Stowed || _hand == null || _socketGrip == null || _weapon == null) return;
            if (WeaponId == "medkit") return;
            PrimaryHandSolved = false;
            SupportHandSolved = false;
            if (HoldActive)
            {
                // Руки ведёт клип: предмет лежит в правой кисти, пальцы на рукояти.
                PlaceHoldInHand();
                HoldRight = Target(_hold.Right.Active ? _hold.Right : _hold.Left, RoaFingerPose.Wrap);
                return;
            }
            Mount();
        }

        public void PlayAttack()
        {
            PlayAttack(0f);
        }

        /// <param name="meleeSwingSeconds">
        /// Полная длительность замаха. Ноль сохраняет локальный быстрый удар;
        /// NPC передаёт рассчитанную длительность для контакта по серверному
        /// дедлайну. Для огнестрела параметр намеренно игнорируется.
        /// </param>
        public void PlayAttack(float meleeSwingSeconds)
        {
            if (!Ready) return;
            NoteHoldAttack();
            if (_melee != null)
            {
                StartSwing(meleeSwingSeconds);
                return;
            }

            _recoilSide = -_recoilSide;
            // Выстрел из опущенного оружия: толчок — когда приклад дошёл до плеча
            // (сначала вскинуть, потом стрелять), иначе он теряется в подъёме.
            float raiseLeft = _hold != null && _hold.Firearm ? (1f - _raise) * RaiseUpSeconds : 0f;
            _recoilStartedAt = Time.time + raiseLeft;
        }

        /// <summary>
        /// Stop the transient attack layer without unequipping the weapon.
        /// Hit and death presentation own a higher priority than recoil or a
        /// melee swing, so their pose must not keep bending the same bones.
        /// </summary>
        public void CancelAttackPose()
        {
            _swingStartedAt = -1f;
            _recoilStartedAt = -100f;
        }

        public void PlayBlockedContact()
        {
            _contactBumpStartedAt = Time.time;
        }

        /// <summary>Позвонки, по которым раскладывается доворот корпуса.</summary>
        private static readonly string[] TorsoBones = { "spine_01", "spine_02", "spine_03" };
        private static readonly Vector3[] RecoilOffsets =
        {
            // Толчок уходит в корпус: плечи откидываются назад, а не только кисти.
            new Vector3(-0.022f, 0.004f, 0.006f),
            new Vector3(-0.042f, 0.006f, 0.008f),
            new Vector3(-0.034f, 0.004f, 0.004f)
        };

        private static readonly Dictionary<string, GltfImport> WeaponCache = new Dictionary<string, GltfImport>();
        private static int _weaponCacheSession;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetModelCache()
        {
            _weaponCacheSession++;
            RoaModelImportLifetime.Clear(WeaponCache);
        }

        /// <summary>
        /// Огнестрел: всё это держится одним и тем же хватом
        /// (APPROVED_FIREARM_GRIP_PROFILES, 04d:21). Ближний бой — knife, axe,
        /// pickaxe, handPump — использует собственные позы и сюда не входит.
        /// </summary>
        private static readonly HashSet<string> Firearms = new HashSet<string>
        {
            "pistol", "revolver", "sawedOffShotgun", "smg", "rifle", "assaultRifle",
            "machineGun", "laserPistol", "flamethrower", "plasmaRifle", "shotgun",
            "rocketLauncher"
        };

        public static bool IsFirearm(string weaponId)
        {
            return !string.IsNullOrEmpty(weaponId)
                && Firearms.Contains(RoaApocalypseModels.WeaponRig(weaponId));
        }

        /// <summary>
        /// Оружие, которое держат в руках моделью. Кулакам и id без профиля
        /// грузить нечего: для них смена завершена, как только id запомнен.
        /// </summary>
        private static bool HasModel(string weaponId)
        {
            return weaponId == "medkit" || IsFirearm(weaponId) || RoaMeleeGrip.Get(weaponId) != null;
        }

        /// <summary>
        /// Куда тянется левая рука при перезарядке и как её доворачивать.
        /// APPROVED_FIREARM_GRIP_PROFILES, 04d:20. Узлы ищутся по порядку:
        /// первый найденный и есть цель; если нет ни одного — берётся fallback,
        /// смещение прямо в системе координат оружия.
        /// </summary>
        private sealed class ReloadProfile
        {
            public string[] Nodes;
            public Vector3 Rotation;
            public Vector3 Fallback;
        }

        private static readonly Dictionary<string, ReloadProfile> ReloadProfiles =
            new Dictionary<string, ReloadProfile>
            {
                { "pistol", new ReloadProfile { Nodes = new[] { "breech_cap", "socket_reload" }, Rotation = new Vector3(0.05f, -0.25f, -1.0f), Fallback = new Vector3(0f, -0.13f, 0.015f) } },
                { "rifle", new ReloadProfile { Nodes = new[] { "cartridge_clip", "bolt", "socket_reload" }, Rotation = new Vector3(-0.55f, 0.05f, -0.25f), Fallback = new Vector3(0f, 0.02f, -0.11f) } },
                { "assaultRifle", new ReloadProfile { Nodes = new[] { "magazine", "socket_reload" }, Rotation = new Vector3(0.05f, -0.25f, -0.9f), Fallback = new Vector3(0f, -0.16f, -0.07f) } },
                { "machineGun", new ReloadProfile { Nodes = new[] { "ammo_box", "socket_reload" }, Rotation = new Vector3(-0.15f, -0.35f, -0.55f), Fallback = new Vector3(0.1f, -0.13f, -0.08f) } },
                { "laserPistol", new ReloadProfile { Nodes = new[] { "energy_core", "socket_reload" }, Rotation = new Vector3(0f, -0.4f, -0.85f), Fallback = new Vector3(0f, 0.04f, -0.08f) } },
                { "flamethrower", new ReloadProfile { Nodes = new[] { "fuel_tank", "socket_reload" }, Rotation = new Vector3(-0.3f, -0.15f, -0.65f), Fallback = new Vector3(0f, 0.07f, 0.1f) } },
                { "plasmaRifle", new ReloadProfile { Nodes = new[] { "energy_core", "socket_reload" }, Rotation = new Vector3(-0.2f, -0.5f, -0.55f), Fallback = new Vector3(0f, 0.09f, -0.13f) } },
                { "shotgun", new ReloadProfile { Nodes = new[] { "reload_shell", "socket_reload", "pump" }, Rotation = new Vector3(-0.55f, 0f, -0.35f), Fallback = new Vector3(-0.07f, -0.02f, -0.13f) } },
                { "rocketLauncher", new ReloadProfile { Nodes = new[] { "rocket_round", "socket_reload" }, Rotation = new Vector3(-0.15f, -0.55f, -0.4f), Fallback = new Vector3(0f, 0.08f, 0.22f) } },
                { "revolver", new ReloadProfile { Nodes = new[] { "cylinder", "socket_reload" }, Rotation = new Vector3(0.05f, -0.25f, -1.0f), Fallback = new Vector3(0f, 0.06f, 0.1f) } },
                { "sawedOffShotgun", new ReloadProfile { Nodes = new[] { "reload_shell", "socket_reload" }, Rotation = new Vector3(-0.55f, 0f, -0.35f), Fallback = new Vector3(0.04f, -0.02f, 0.2f) } },
                { "smg", new ReloadProfile { Nodes = new[] { "magazine", "socket_reload" }, Rotation = new Vector3(0.05f, -0.25f, -0.9f), Fallback = new Vector3(0f, 0.1f, -0.15f) } }
            };

        /// <summary>Длительность перезарядки по умолчанию, с. 04d:1507.</summary>
        private const float DefaultReloadSeconds = 0.82f;

        /// <summary>Доля фазы на разгон и на возврат руки. 04d:1527.</summary>
        private const float ReloadEdge = 0.22f;

        private float _reloadStartedAt = -1f;
        private float _reloadDuration = DefaultReloadSeconds;
        private ReloadProfile _reloadProfile;
        private Transform _reloadNode;

        /// <summary>Идёт ли перезарядка. Для диагностики.</summary>
        public bool Reloading { get { return ReloadPhase() >= 0f; } }

        /// <summary>
        /// Запустить визуал перезарядки. Момент и длительность задаёт сервер:
        /// у себя — ack на reloadWeapon, у чужих — событие playerReloaded.
        /// </summary>
        public void StartReload(float durationSeconds)
        {
            _reloadDuration = Mathf.Max(0.5f, durationSeconds > 0f ? durationSeconds : DefaultReloadSeconds);
            _reloadStartedAt = Time.time;
        }

        /// <summary>Вернуть руку в боевую стойку перед следующим разрешённым выстрелом.</summary>
        public void CancelReload()
        {
            _reloadStartedAt = -1f;
        }

        /// <summary>Фаза перезарядки 0..1, либо −1 если она не идёт.</summary>
        private float ReloadPhase()
        {
            if (_reloadStartedAt < 0f) return -1f;

            float phase = (Time.time - _reloadStartedAt) / _reloadDuration;
            if (phase < 0f || phase >= 1f) return -1f;

            return phase;
        }

        /// <summary>Id оружия, которое сейчас в руках. Пусто или «fists» — руки свободны.</summary>
        public string WeaponId { get; private set; }

        /// <summary>Id оружия, модель которого сейчас грузится. Пусто — загрузки нет.</summary>
        public string LoadingId { get; private set; } = string.Empty;

        /// <summary>
        /// Высота рукояти в мире. По ней берётся точка прицела: если брать курсор
        /// с земли, а ствол держать на высоте груди, между ними у наклонной камеры
        /// набегает около метра, и доворот доходит до 48° — оружие выкручивается
        /// из кисти. На высоте ствола остаётся смещение в единицы градусов (04d:1222).
        /// </summary>
        public float GripHeight
        {
            get { return _socketGrip != null ? _socketGrip.position.y : 0f; }
        }

        public bool TryGetGripHeight(out float height)
        {
            height = _socketGrip != null ? _socketGrip.position.y : 0f;
            return _socketGrip != null;
        }

        public bool TryGetMuzzle(out Vector3 worldPosition)
        {
            if (_socketMuzzle != null)
            {
                worldPosition = _socketMuzzle.position;
                return true;
            }
            worldPosition = Vector3.zero;
            return false;
        }
        private Transform _weapon;
        private readonly RoaAuthoredSocketPose _socketPose=new RoaAuthoredSocketPose();
        private GameObject _modVisual;
        private Transform _baseVisualMuzzle;
        private Transform _baseVisualSupport;
        private Newtonsoft.Json.Linq.JObject _weaponMods = new Newtonsoft.Json.Linq.JObject();

        public void ApplyModifications(Newtonsoft.Json.Linq.JObject mods)
        {
            _weaponMods = mods != null ? (Newtonsoft.Json.Linq.JObject)mods.DeepClone() : new Newtonsoft.Json.Linq.JObject();
            if (_modVisual == null) return;
            var visual = _modVisual.GetComponent<RoaWeaponModificationVisual>();
            if (visual == null) visual = _modVisual.AddComponent<RoaWeaponModificationVisual>();
            visual.Apply(WeaponId, _weaponMods);
            _socketMuzzle = visual.Muzzle != null ? visual.Muzzle : _baseVisualMuzzle;
            _visualSupportGrip = visual.SupportGrip != null ? visual.SupportGrip : _baseVisualSupport;
        }
        private Transform _socketGrip;
        private Transform _socketMuzzle;
        private Transform _hand;
        private Transform _corpseHand, _corpseWeapon;
        private Matrix4x4 _corpseHandToWeapon;
        public Transform DeathDropVisual => Ready && !Stowed && WeaponId != "medkit" ? _weapon : null;

        public void FollowCorpseHand(Transform hand)
        {
            if (hand == null) { _corpseHand = _corpseWeapon = null; return; }
            if (_weapon == null) return;
            if (_corpseHand != hand || _corpseWeapon != _weapon)
                _corpseHandToWeapon = hand.worldToLocalMatrix * _weapon.localToWorldMatrix;
            _corpseHand = hand; _corpseWeapon = _weapon;
        }

        /// <summary>Корень персонажа — по нему щуп отличает свои коллайдеры от чужих.</summary>
        private Transform _owner;

        private Transform _socketGripLeft;
        private Transform _visualSupportGrip;
        private RoaIkChain _supportArm;
        private RoaIkChain _primaryArm;

        private RoaMeleeGrip.Profile _melee;
        private readonly Transform[] _spine = new Transform[RoaMeleeGrip.SpineBones.Length];
        private Transform _hips;
        private float _swingStartedAt = -1f;

        /// <summary>Оружие ближнего боя в руках.</summary>
        public bool IsMeleeEquipped { get { return _melee != null; } }

        /// <summary>Левая рука дотянулась до цевья. Для диагностики.</summary>
        public bool SupportHandSolved { get; private set; }

        public bool DualWield { get; set; }
        public bool PrimaryHandSolved { get; private set; }

        private Dictionary<string, Transform> _bones;
        private readonly Transform[] _torso = new Transform[TorsoBones.Length];

        public bool Ready { get; private set; }
        private int _loadRequest;

        /// <summary>Остаток доворота, который забрал корпус, рад. Для диагностики.</summary>
        public float TorsoResidual { get; private set; }

        /// <summary>Насколько ствол довернули в кисти, рад. Для диагностики.</summary>
        public float WeaponConverge { get; private set; }

        /// <summary>Убрать оружие из рук: руки возвращаются к клипу локомоции.</summary>
        public void Unequip()
        {
            _loadRequest++;
            ClearWeapon();
        }

        /// <summary>Оружие спрятано, но не снято: руки седока держат руль.</summary>
        public bool Stowed { get; private set; }

        public void SetStowed(bool stowed)
        {
            Stowed = stowed;
            if (_weapon != null && _weapon.gameObject.activeSelf == stowed) _weapon.gameObject.SetActive(!stowed);
        }

        private void ClearWeapon()
        {
            if (_weapon != null) { _weapon.gameObject.SetActive(false); DestroyModel(_weapon.gameObject); }

            _weapon = null;
            _socketGrip = null;
            _socketMuzzle = null;
            WeaponId = string.Empty;
            LoadingId = string.Empty;
            Ready = false;
            TorsoResidual = 0f;
            WeaponConverge = 0f;
            _obstructedBlend = 0f;
            _contactBumpStartedAt = -100f;
            _recoilStartedAt = -100f;
            _recoilSide = 1f;
            _reloadStartedAt = -1f;
            _reloadProfile = null;
            _reloadNode = null;
            _socketGripLeft = null;
            _visualSupportGrip = null;
            _supportArm = null;
            _primaryArm = null;
            _melee = null;
            _swingStartedAt = -1f;
            _hold = null;
            _visualRoot = null;
            HoldRight = default;
            HoldLeft = default;
            _throwStartedAt = -1f;
            _lastAttackAt = -100f;
            DualWield = false;
            PrimaryHandSolved = false;
        }

        public async Task Load(string baseUrl, string weaponId, Transform characterRoot,
                               Dictionary<string, Transform> bones)
        {
            if (WeaponId == weaponId && (Ready || !HasModel(weaponId))) return;
            // Эта модель уже грузится: снимок, пришедший посреди загрузки, её
            // не перезапускает, иначе частые снимки не дают ей доехать.
            if (!string.IsNullOrEmpty(LoadingId) && LoadingId == weaponId) return;

            int request = ++_loadRequest;
            ClearWeapon();
            LoadingId = weaponId;
            try { await LoadModel(request, baseUrl, weaponId, characterRoot, bones); }
            finally { if (request == _loadRequest) LoadingId = string.Empty; }
        }

        private static void DestroyModel(Object model)
        {
            if (model == null) return;
            if (Application.isPlaying) Object.Destroy(model);
            else Object.DestroyImmediate(model);
        }

        private async Task LoadModel(int request, string baseUrl, string weaponId, Transform characterRoot,
                                     Dictionary<string, Transform> bones)
        {
            _bones = bones;
            _owner = characterRoot != null ? characterRoot.root : null;

            // A held medical item follows the real right hand, without firearm
            // aim/recoil IK. Unknown-item fallback used to leave it invisible.
            if (weaponId == "medkit" && bones != null && bones.TryGetValue("hand_r", out _hand) && _hand != null)
            {
                RoaApocalypseCharacterSkin skin = characterRoot.GetComponentInParent<RoaApocalypseCharacterSkin>();
                Transform medicalHand = skin != null ? skin.VisibleHand(false) : null;
                if (medicalHand == null) medicalHand = _hand;
                GameObject medical = await RoaItemModelCatalog.InstantiateInactive(baseUrl, weaponId, medicalHand);
                if (request != _loadRequest || characterRoot == null || medical == null
                    || !RoaItemModelCatalog.MountMedicalCase(medical, medicalHand))
                {
                    if (medical != null) DestroyModel(medical);
                    return;
                }
                _weapon = medical.transform;
                _socketGrip = RoaItemModelCatalog.FindSocket(_weapon, "socket_grip_r");
                RoaVisibilityGate medicalGate = characterRoot.GetComponentInParent<RoaVisibilityGate>();
                if (medicalGate != null) { medicalGate.Invalidate(); medicalGate.SetVisible(medicalGate.IsVisible); }
                medical.SetActive(!Stowed);
                WeaponId = weaponId;
                Ready = true;
                return;
            }

            _melee = RoaMeleeGrip.Get(weaponId);

            if (!IsFirearm(weaponId) && _melee == null)
            {
                // Кулаки и всё, для чего нет профиля: руки остаются свободными.
                // Id всё равно запоминаем, иначе каждый серверный снимок видит
                // «другое» оружие и снова его меняет.
                WeaponId = weaponId;
                return;
            }

            if (!bones.TryGetValue("hand_r", out _hand) || _hand == null)
            {
                Debug.LogWarning("[ROA] Нет кости hand_r — оружие не подключено.");
                return;
            }

            for (int i = 0; i < TorsoBones.Length; i++)
            {
                Transform bone;
                bones.TryGetValue(TorsoBones[i], out bone);
                _torso[i] = bone;
            }

            await RoaWeaponGrip.Ensure(baseUrl);
            if (request != _loadRequest || characterRoot == null || !RoaWeaponGrip.Ready) return;

            string rigId = RoaApocalypseModels.WeaponRig(weaponId);
            _shortGun = rigId.Contains("istol") || rigId.Contains("revolver") || rigId.Contains("sawedOff");
            string url = baseUrl.TrimEnd('/') + "/assets/models/weapons/weapon_" + rigId + ".glb";
            GltfImport import = await LoadCached(rigId, url);
            if (request != _loadRequest || characterRoot == null) return;
            if (import == null)
            {
                Debug.LogError("[ROA] Модель оружия не загрузилась: " + url);

                // Иначе каждый серверный снимок будет пробовать снова.
                WeaponId = weaponId;
                return;
            }

            var holder = new GameObject("Weapon:" + weaponId);
            holder.transform.SetParent(characterRoot, false);
            holder.layer = characterRoot.gameObject.layer;

            if (!await import.InstantiateMainSceneAsync(holder.transform))
            {
                Debug.LogError("[ROA] Экземпляр оружия не создан: " + weaponId);
                DestroyModel(holder);
                return;
            }
            if (request != _loadRequest || characterRoot == null)
            {
                DestroyModel(holder);
                return;
            }

            _weapon = holder.transform;
            _socketGrip = FindDeep(_weapon, "socket_grip_r");
            _socketMuzzle = FindDeep(_weapon, "socket_muzzle");
            _socketGripLeft = FindDeep(_weapon, "socket_grip_l");

            // Узел перезарядки: первый найденный из профиля.
            ReloadProfiles.TryGetValue(rigId, out _reloadProfile);
            _reloadNode = null;
            if (_reloadProfile != null)
            {
                foreach (string node in _reloadProfile.Nodes)
                {
                    _reloadNode = FindDeep(_weapon, node);
                    if (_reloadNode != null) break;
                }
            }

            // Цепи рук: 12 итераций, как в оригинале (04d:1172).
            _supportArm = new RoaIkChain(new[]
            {
                Bone(bones, "clavicle_l"),
                Bone(bones, "upperarm_l"),
                Bone(bones, "lowerarm_l"),
                Bone(bones, "hand_l")
            }, 12, 0.001f);

            // Правая рука нужна только ближнему бою: там оружие занимает позицию
            // стойки, и уже к нему подтягивается кисть. У огнестрела наоборот —
            // оружие ставится в кисть, доворачивать её незачем.
            _primaryArm = new RoaIkChain(new[]
            {
                Bone(bones, "clavicle_r"),
                Bone(bones, "upperarm_r"),
                Bone(bones, "lowerarm_r"),
                Bone(bones, "hand_r")
            }, 12, 0.001f);

            for (int i = 0; i < RoaMeleeGrip.SpineBones.Length; i++)
                _spine[i] = Bone(bones, RoaMeleeGrip.SpineBones[i]);
            _hips = Bone(bones, "pelvis");

            // Дуло есть только у огнестрела: у ножа и топора ствола не существует,
            // и требовать socket_muzzle от них — ошибка.
            bool needsMuzzle = _melee == null;

            if (_socketGrip == null || (needsMuzzle && _socketMuzzle == null))
            {
                Debug.LogError("[ROA] У оружия " + weaponId + " нет "
                    + (_socketGrip == null ? "socket_grip_r" : "socket_muzzle") + ".");

                // Помечаем как обработанное, иначе смена оружия будет пытаться
                // загрузить его заново каждый серверный снимок.
                WeaponId = weaponId;
                DestroyModel(holder);
                return;
            }

            GameObject visual = RoaApocalypseVisuals.AttachStatic(
                _weapon, RoaApocalypseModels.Weapon(weaponId), 180f);
            _modVisual = visual;
            if (visual != null)
            {
                RoaApocalypseModels.MarkItem(visual, weaponId);
                RoaWeaponVisualGrip.Result handholds = RoaWeaponVisualGrip.Configure(
                    visual, _weapon, _socketGrip, rigId, _melee == null,
                    _melee == null || _melee.TwoHanded);
                _visualSupportGrip = handholds.Support;
                if (handholds.Muzzle != null) _socketMuzzle = handholds.Muzzle;
                if (handholds.Reload != null) _reloadNode = handholds.Reload;
            }
            BindHold(weaponId, rigId, visual);
            _baseVisualMuzzle = _socketMuzzle;
            _baseVisualSupport = _visualSupportGrip;
            WeaponId = weaponId;
            ApplyModifications(_weaponMods);
            Ready = true;
            if (Stowed) holder.SetActive(false);
            Debug.Log("[ROA] Оружие " + weaponId + " подключено.");
        }

        internal static async Task<GltfImport> LoadCached(string key, string url)
        {
            // Runtime-created clips are released when Play ends. Editor
            // previews must not reuse those imports with domain reload off.
            if (!Application.isPlaying) key = "editor:" + key;
            int session = _weaponCacheSession;
            GltfImport cached;
            if (WeaponCache.TryGetValue(key, out cached)) return cached;

            var import = RoaModelImport.Create();
            if (!await import.Load(RoaModelUrl.Lite(url)))
            {
                import.Dispose();
                return null;
            }

            if (session != _weaponCacheSession) { import.Dispose(); return null; }
            WeaponCache[key] = import;
            return import;
        }

        private static Transform Bone(Dictionary<string, Transform> bones, string name)
        {
            Transform bone;
            return bones.TryGetValue(name, out bone) ? bone : null;
        }

        private Vector3 ArmPole(bool left)
        {
            Transform upper = Bone(_bones, left ? "upperarm_l" : "upperarm_r");
            Vector3 origin = upper != null ? upper.position : (_owner != null ? _owner.position : Vector3.zero);
            Vector3 right = _owner != null ? _owner.right : Vector3.right;
            Vector3 forward = _owner != null ? _owner.forward : Vector3.forward;
            return origin + right * (left ? -0.48f : 0.48f) - forward * 0.18f + Vector3.down * 0.22f;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;

            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindDeep(root.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>Дешёвый дальний LOD: оружие следует за кистью без IK и physics-проб.</summary>
        public void ApplyReduced()
        {
            HoldRight = default;
            HoldLeft = default;
            if (!Ready || Stowed || _weapon == null || _hand == null) return;
            if (_corpseHand != null && _corpseWeapon == _weapon)
            {
                Matrix4x4 pose = _corpseHand.localToWorldMatrix * _corpseHandToWeapon;
                _weapon.SetPositionAndRotation(pose.GetColumn(3), pose.rotation);
                return;
            }
            if (WeaponId == "medkit") return;
            if (HoldActive) { PlaceHoldInHand(); return; }
            Mount();
        }

        /// <summary>
        /// Обновить хват, оружие и доворот корпуса.
        /// Вызывать в LateUpdate после процедурной позы: та задаёт положение таза
        /// и позвоночника, от которых считается кисть.
        /// </summary>
        /// <param name="aimPoint">Точка прицеливания в мире (курсор на земле).</param>
        public void Apply(Vector3 aimPoint, bool hasAim)
        {
            if (!Ready || Stowed) return;
            if (WeaponId == "medkit") return;

            TorsoResidual = 0f;
            WeaponConverge = 0f;
            HoldRight = default;
            HoldLeft = default;

            // Хват по модели: стойка класса, кисти на местах рук самой модели.
            if (HoldActive)
            {
                ApplyHold(aimPoint, hasAim);
                return;
            }

            // Ближний бой идёт своим путём: у него три стойки, оружие
            // размещается ДО руки, а из общего хвата берутся только пальцы —
            // позу рук и корпуса задаёт стойка.
            if (_melee != null)
            {
                RoaWeaponGrip.ApplyFingersTo(_bones);
                ApplyMelee();
                return;
            }

            // 1. Поза хвата поверх клипа локомоции: руки, кисти и пальцы.
            RoaWeaponGrip.ApplyTo(_bones);

            // Короткий импульс не останавливает ноги. Он добавляется после клипа
            // и хвата, а последующий IK снова точно посадит левую руку на цевьё.
            ApplyFirearmRecoil();

            // The generic approved rifle clip lifts the weapon to eye height.
            // Use the player's edited wrist position as the common firearm
            // stance, then let each visible weapon supply its own handholds.
            if (_primaryArm != null && _primaryArm.Ready && _weapon.parent != null)
                PrimaryHandSolved = _primaryArm.Solve(
                    _weapon.parent.TransformPoint(RoaWeaponGripPose.RightWristLocal),
                    null, ArmPole(false));

            // У пары пистолетов каждая рука держит свой ствол. На перезарядке
            // правая кисть уходит вниз и к центру через ту же IK-цепь.
            ApplyDualReloadPrimaryPose();

            // 2. Оружие в кисть.
            Mount();
            LevelFirearm();

            // 3. Упор впереди — ствол уходит вверх, а доворот к курсору гасится:
            // иначе оружие «летает», пытаясь навестись сквозь препятствие.
            UpdateObstruction();

            if (!hasAim)
            {
                Finish();
                return;
            }

            // 4. Ствол доворачивается к курсору в пределах своего лимита.
            float residual = ConvergeToAim(aimPoint);

            if (Mathf.Abs(residual) <= 0.002f)
            {
                Finish();
                return;
            }

            // 5. Остаток забирает корпус, после чего оружие ставится заново:
            // рука уехала вместе с корпусом.
            float appliedTorso = RotateTorsoTowardAim(residual);
            if (Mathf.Abs(appliedTorso) < 0.0005f)
            {
                Finish();
                return;
            }

            // Публикуем ПРИМЕНЁННЫЙ доворот, а не запрошенный: запрошенный может
            // превышать предел 1.2 рад, и тогда цифра врала бы о позе.
            TorsoResidual = appliedTorso;
            Mount();
            ConvergeToAim(aimPoint);

            // Подъём — последним: он считается от уже наведённого ствола.
            Finish();
        }

        /// <summary>
        /// Проверить, упирается ли ствол в геометрию. Щуп идёт вдоль ствола
        /// прошлого кадра. Портирует updateApprovedWeaponObstruction(), 04d:1286.
        /// </summary>
        private void UpdateObstruction()
        {
            float target = 0f;

            Vector3 grip = _socketGrip.position;
            Vector3 barrel = _socketMuzzle.position - grip;
            barrel.y = 0f;

            if (barrel.magnitude > MinBarrelLength)
            {
                Vector3 dir = barrel.normalized;

                Vector3 start = grip + dir * 0.08f;
                Vector3 end = grip + dir * ObstructionDistance;
                target = ObstructionAmount(start, end, ObstructionRadius, _owner, _weapon);
            }

            _obstructedBlend = SmoothObstruction(_obstructedBlend, target, Time.deltaTime);
        }

        /// <summary>
        /// Есть ли препятствие на всём отрезке щупа. Собственные коллайдеры
        /// персонажа и оружия не считаются.
        /// </summary>
        public static bool IsSegmentBlocked(Vector3 start, Vector3 end, float radius,
                                            Transform owner, Transform weapon)
        {
            return ObstructionAmount(start, end, radius, owner, weapon) > 0f;
        }

        /// <summary>
        /// Непрерывная величина упора 0..1. Стена у конца щупа лишь начинает
        /// поднимать ствол, стена у рукояти переводит оружие в полный high-ready.
        /// </summary>
        public static float ObstructionAmount(Vector3 start, Vector3 end, float radius,
                                              Transform owner, Transform weapon)
        {
            int count = Physics.OverlapSphereNonAlloc(start, radius, ProbeHits,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                Collider hit = ProbeHits[i];
                if (!IgnoredProbeCollider(hit, owner, weapon)) return 1f;
            }

            Vector3 segment = end - start;
            float distance = segment.magnitude;
            if (distance <= 0.001f) return 0f;

            int castCount = Physics.SphereCastNonAlloc(start, radius, segment / distance,
                ProbeCastHits, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < castCount; i++)
            {
                RaycastHit hit = ProbeCastHits[i];
                if (!IgnoredProbeCollider(hit.collider, owner, weapon))
                    nearest = Mathf.Min(nearest, hit.distance);
            }

            return float.IsPositiveInfinity(nearest)
                ? 0f
                : Mathf.Clamp01(1f - nearest / distance);
        }

        /// <summary>Экспоненциальное сглаживание не зависит от частоты кадров.</summary>
        public static float SmoothObstruction(float current, float target, float dt)
        {
            current = Mathf.Clamp01(current);
            target = Mathf.Clamp01(target);
            float rate = target > current ? ObstructionRaiseRate : ObstructionReleaseRate;
            float blend = 1f - Mathf.Exp(-rate * Mathf.Clamp(dt, 0f, 0.1f));
            float result = Mathf.Lerp(current, target, blend);
            if (target <= 0f && result < 0.005f) return 0f;
            return result;
        }

        private static bool IgnoredProbeCollider(Collider hit, Transform owner, Transform weapon)
        {
            if (hit == null) return true;
            if (weapon != null && hit.transform.IsChildOf(weapon)) return true;
            if (owner != null && hit.transform.IsChildOf(owner)) return true;
            return false;
        }

        /// <summary>Начать замах: три стойки проигрываются по фазе.</summary>
        public void StartSwing(float durationSeconds)
        {
            _swingStartedAt = Time.time;
            _swingDuration = Mathf.Max(0.18f,
                durationSeconds > 0f ? durationSeconds : RoaMeleeGrip.DefaultSwingSeconds);
        }

        private float _swingDuration = RoaMeleeGrip.DefaultSwingSeconds;

        /// <summary>Фаза замаха 0..1, либо −1 если удара нет.</summary>
        private float SwingPhase()
        {
            if (_swingStartedAt < 0f) return -1f;

            float phase = (Time.time - _swingStartedAt) / _swingDuration;
            return phase >= 0f && phase < 1f ? phase : -1f;
        }

        /// <summary>
        /// Ближний бой. Порядок обратный огнестрелу: оружие занимает позицию
        /// стойки в системе координат персонажа, и уже к его рукояти
        /// подтягивается кисть. applyApprovedMeleeGrip(), 04d:1722.
        /// </summary>
        private void ApplyMelee()
        {
            PrimaryHandSolved = false;
            SupportHandSolved = false;
            Vector3 primary;
            Vector3 direction;
            Vector3 spine;
            RoaMeleeGrip.Sample(_melee, SwingPhase(), out primary, out direction, out spine);

            ApplyMeleeSpine(spine);

            Transform parent = _weapon.parent;
            if (parent == null) return;

            // Направление оружия в его собственных координатах: у двуручного —
            // от рукояти к цевью, у одноручного — заданная ось.
            Matrix4x4 primaryLocal = _socketPose.Local(_weapon,_socketGrip);
            Vector3 source = _melee.SourceAxis;

            if (_melee.TwoHanded && _socketGripLeft != null)
            {
                Matrix4x4 supportLocal = _weapon.worldToLocalMatrix * _socketGripLeft.localToWorldMatrix;
                source = (Vector3)supportLocal.GetColumn(3) - (Vector3)primaryLocal.GetColumn(3);
            }

            if (source.sqrMagnitude < 1e-6f) return;

            Quaternion rotation = Quaternion.FromToRotation(source.normalized, direction);

            // Крен вокруг оси оружия. Знак обратный авторскому: при зеркалении Z
            // направление вращения меняется.
            if (Mathf.Abs(_melee.Roll) > 0.0001f)
                rotation = Quaternion.AngleAxis(-_melee.Roll * Mathf.Rad2Deg, direction) * rotation;

            Vector3 offset = rotation * (Vector3)primaryLocal.GetColumn(3);

            _weapon.localPosition = primary - offset;
            _weapon.localRotation = rotation;

            // Кисть подтягивается к рукояти уже размещённого оружия.
            if (_primaryArm != null && _primaryArm.Ready)
            {
                Matrix4x4 handToSocket = RoaWeaponGrip.HandToMount * Matrix4x4.Translate(PrimarySocketOffset);
                // Model scale sizes the mesh, not the hand-to-grip offset in
                // metres. Using the scaled socket matrix left the knife's
                // handle several centimetres away from the palm.
                Matrix4x4 socketWorld = Matrix4x4.TRS(_socketGrip.position,
                    _socketGrip.rotation, Vector3.one);
                Matrix4x4 handWorld = socketWorld * handToSocket.inverse;
                PrimaryHandSolved = _primaryArm.Solve(handWorld.GetColumn(3), RoaBoneSpace.NativeRotation(_primaryArm.End,handWorld.rotation), ArmPole(false));
            }

            if (!_melee.TwoHanded || _socketGripLeft == null) return;

            if (_supportArm != null && _supportArm.Ready)
            {
                Matrix4x4 socketLocal = _weapon.worldToLocalMatrix
                    * (_visualSupportGrip != null ? _visualSupportGrip : _socketGripLeft).localToWorldMatrix;
                Vector3 position = (Vector3)socketLocal.GetColumn(3)
                    + (_visualSupportGrip != null ? Vector3.zero : RoaWeaponGrip.SupportHandOffset);

                Quaternion rot = RoaWeaponGrip.SupportHandRotation * Quaternion.Euler(
                    _melee.SupportRotation.x * Mathf.Rad2Deg,
                    _melee.SupportRotation.y * Mathf.Rad2Deg,
                    _melee.SupportRotation.z * Mathf.Rad2Deg);

                Matrix4x4 handWorld = _weapon.localToWorldMatrix * Matrix4x4.TRS(position, rot, Vector3.one);
                SupportHandSolved = _supportArm.Solve(handWorld.GetColumn(3), RoaBoneSpace.NativeRotation(_supportArm.End,handWorld.rotation), ArmPole(true));
            }
        }

        /// <summary>
        /// Доворот позвоночника в стойке ближнего боя. Веса растут снизу вверх,
        /// поэтому корпус изгибается дугой. applyApprovedMeleeSpinePose(), 04d:1615.
        /// </summary>
        private void ApplyMeleeSpine(Vector3 rotation)
        {
            if (rotation.sqrMagnitude < 1e-8f) return;

            for (int i = 0; i < _spine.Length; i++)
            {
                if (_spine[i] == null) continue;

                float weight = RoaMeleeGrip.SpineWeights[i];
                RoaBoneSpace.AddLocal(_spine[i], Quaternion.Euler(
                    rotation.x * weight * Mathf.Rad2Deg,
                    rotation.y * weight * Mathf.Rad2Deg,
                    rotation.z * weight * Mathf.Rad2Deg));
            }
        }

        /// <summary>
        /// Толчок выстрела поверх уже наведённого ствола: оружие подбрасывает
        /// дулом вверх вокруг рукояти и отводит к плечу, правая кисть идёт с ним
        /// (видимая рука тянется к ней), а левая затем снова садится на цевьё.
        /// Двуручному оружию толчок крупнее, пистолету — резче и меньше.
        /// </summary>
        private void ApplyWeaponKick()
        {
            float weight = RecoilWeight;
            if (weight <= 0.001f || _weapon == null || _socketGrip == null || _hand == null) return;
            Vector3 grip = _socketGrip.position;
            Vector3 barrel = _socketMuzzle != null ? (_socketMuzzle.position - grip) : _weapon.forward;
            if (barrel.sqrMagnitude < 1e-6f) return;
            barrel.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, barrel);
            if (side.sqrMagnitude < 1e-6f) return;
            bool longGun = !_shortGun;
            // Толчок заметен с игровой камеры, но не театрален: ствол подбрасывает на
            // 8° (пистолет — кисть на 12°), назад в плечо на 5 см (пистолет — локти на 4 см),
            // и за 0.3 с оружие возвращается.
            float scale = _hold != null ? _hold.RecoilScale : 1f;
            float pitch = (longGun ? 8f : 12f) * weight * scale;
            float back = (longGun ? 0.05f : 0.04f) * weight * Mathf.Max(scale, 0.35f);
            Quaternion climb = Quaternion.AngleAxis(-pitch, side.normalized);
            Vector3 push = -barrel * back;
            Vector3 handOffset = _hand.position - grip;
            _hand.SetPositionAndRotation(grip + push + climb * handOffset, climb * _hand.rotation);
            Vector3 weaponOffset = _weapon.position - grip;
            _weapon.SetPositionAndRotation(grip + push + climb * weaponOffset, climb * _weapon.rotation);
        }

        private void ApplyFirearmRecoil()
        {
            float weight = RecoilWeight;
            if (weight <= 0.001f) return;

            int count = Mathf.Min(_torso.Length, RecoilOffsets.Length);
            for (int i = 0; i < count; i++)
            {
                Transform bone = _torso[i];
                if (bone == null) continue;
                Vector3 radians = RecoilOffsets[i] * weight;
                radians.y *= _recoilSide;
                radians.z *= _recoilSide;
                RoaBoneSpace.AddLocal(bone, Quaternion.Euler(radians * Mathf.Rad2Deg));
            }
        }

        /// <summary>
        /// Завершение кадра: сначала подъём ствола, затем левая рука — она
        /// тянется к уже окончательному положению цевья.
        /// </summary>
        private void Finish()
        {
            ApplyReadyRaise();
            ApplyWeaponKick();
            if (DualWield) SupportHandSolved = false;
            else SolveSupportHand();
        }

        private void ApplyDualReloadPrimaryPose()
        {
            if (!DualWield || _primaryArm == null || !_primaryArm.Ready || _weapon == null) return;
            PrimaryHandSolved = false;

            float phase = ReloadPhase();
            if (phase < 0f) return;
            float blend = Mathf.Sin(phase * Mathf.PI);

            Transform root = _weapon.parent;
            if (root == null) return;
            Matrix4x4 handLocal = root.worldToLocalMatrix * RoaBoneSpace.LegacyWorld(_hand);
            Vector3 position = (Vector3)handLocal.GetColumn(3)
                + new Vector3(-0.10f, -0.14f, -0.09f) * blend;
            Quaternion rotation = handLocal.rotation
                * Quaternion.Euler(18f * blend, 14f * blend, -22f * blend);
            Matrix4x4 handWorld = root.localToWorldMatrix
                * Matrix4x4.TRS(position, rotation, Vector3.one);
            PrimaryHandSolved = _primaryArm.Solve(
                handWorld.GetColumn(3), RoaBoneSpace.NativeRotation(_hand,handWorld.rotation), ArmPole(false));
        }

        /// <summary>
        /// Поставить левую кисть на цевье. Цель берётся от сокета socket_grip_l
        /// самого оружия плюс поправка из позы хвата, поэтому рука садится
        /// правильно на любую модель, а не только на автомат.
        /// approvedWeaponSupportTarget() + solveApprovedSupportArm(), 04d:1512, 1218.
        /// </summary>
        private void SolveSupportHand()
        {
            SupportHandSolved = false;

            if (_supportArm == null || !_supportArm.Ready
                || (_visualSupportGrip == null && _socketGripLeft == null)) return;

            // Поза сокета цевья внутри оружия.
            Matrix4x4 socketLocal = _weapon.worldToLocalMatrix
                * (_visualSupportGrip != null ? _visualSupportGrip : _socketGripLeft).localToWorldMatrix;
            Vector3 gripPosition = (Vector3)socketLocal.GetColumn(3)
                + (_visualSupportGrip != null ? Vector3.zero : RoaWeaponGrip.SupportHandOffset);
            Quaternion gripRotation = RoaWeaponGrip.SupportHandRotation;

            Vector3 localPosition = gripPosition;
            Quaternion localRotation = gripRotation;

            // Перезарядка: рука уходит к магазину и возвращается. Края фазы
            // сглажены, поэтому переход не выглядит рывком.
            float phase = ReloadPhase();
            if (phase >= 0f && _reloadProfile != null)
            {
                Vector3 reloadPosition;
                if (_reloadNode != null)
                {
                    Matrix4x4 nodeLocal = _weapon.worldToLocalMatrix * _reloadNode.localToWorldMatrix;
                    reloadPosition = nodeLocal.GetColumn(3);
                }
                else
                {
                    reloadPosition = _reloadProfile.Fallback;
                }

                Quaternion reloadRotation = gripRotation * Quaternion.Euler(
                    _reloadProfile.Rotation.x * Mathf.Rad2Deg,
                    _reloadProfile.Rotation.y * Mathf.Rad2Deg,
                    _reloadProfile.Rotation.z * Mathf.Rad2Deg);

                float raw = phase < ReloadEdge
                    ? phase / ReloadEdge
                    : (phase > 1f - ReloadEdge ? (1f - phase) / ReloadEdge : 1f);

                float blend = Mathf.Clamp01(raw);
                float eased = blend * blend * (3f - 2f * blend);

                localPosition = Vector3.Lerp(gripPosition, reloadPosition, eased);
                localRotation = Quaternion.Slerp(gripRotation, reloadRotation, eased);
            }

            Matrix4x4 handLocal = Matrix4x4.TRS(localPosition, localRotation, Vector3.one);
            Matrix4x4 handWorld = _weapon.localToWorldMatrix * handLocal;

            SupportHandSolved = _supportArm.Solve(handWorld.GetColumn(3), RoaBoneSpace.NativeRotation(_supportArm.End,handWorld.rotation), ArmPole(true));
        }

        /// <summary>
        /// Поднять ствол вокруг рукояти: дуло уходит вверх, рукоять остаётся
        /// в кисти. applyApprovedWeaponReadyRaise(), 04d:1322.
        /// </summary>
        private void ApplyReadyRaise()
        {
            float contactBump = ContactBumpWeight;
            if (_obstructedBlend <= 0.01f && contactBump <= 0.001f) return;

            Vector3 pivot = _socketGrip.position;
            Vector3 barrel = _socketMuzzle.position - pivot;
            barrel.y = 0f;
            if (barrel.sqrMagnitude < 0.002f) return;

            // Ось «вправо» относительно ствола: поворот вокруг неё задирает дуло.
            Vector3 axis = Vector3.Cross(barrel.normalized, Vector3.up).normalized;
            float angle = _obstructedBlend * ReadyRaiseAngle + contactBump * ContactBumpAngle;
            _weapon.RotateAround(pivot, axis, angle * Mathf.Rad2Deg);
        }

        /// <summary>Поставить оружие так, чтобы его сокет хвата пришёл в кисть. 04d:1414.</summary>
        private void Mount()
        {
            Matrix4x4 mountWorld = RoaBoneSpace.LegacyWorld(_hand) * RoaWeaponGrip.HandToMount;
            Matrix4x4 targetWorld = mountWorld * Matrix4x4.Translate(PrimarySocketOffset);

            // Поза сокета внутри самого оружия — её и надо «вычесть».
            Matrix4x4 weaponWorld = targetWorld * _socketPose.Inverse(_weapon,_socketGrip);

            _weapon.SetPositionAndRotation(weaponWorld.GetColumn(3), weaponWorld.rotation);
        }

        /// <summary>Level the visible barrel by rotating the wrist, keeping the trigger in the palm.</summary>
        private void LevelFirearm()
        {
            if (_socketMuzzle == null || _socketGrip == null || _hand == null) return;
            Vector3 barrel = _socketMuzzle.position - _socketGrip.position;
            Vector3 horizontal = Vector3.ProjectOnPlane(barrel, Vector3.up);
            if (barrel.sqrMagnitude < 0.0025f || horizontal.sqrMagnitude < 0.0025f) return;
            Quaternion correction = Quaternion.FromToRotation(barrel.normalized, horizontal.normalized);
            float degrees = Quaternion.Angle(Quaternion.identity, correction);
            if (degrees > 55f)
                correction = Quaternion.Slerp(Quaternion.identity, correction, 55f / degrees);
            _hand.rotation = correction * _hand.rotation;
            Mount();
        }

        /// <summary>
        /// Довернуть оружие вокруг сокета хвата так, чтобы ствол смотрел в курсор.
        /// Возвращает остаток, который не влез в предел. 04d:1348.
        /// </summary>
        private float ConvergeToAim(Vector3 aim)
        {
            Vector3 pivot = _socketGrip.position;
            Vector3 tip = _socketMuzzle.position;

            float barrelX = tip.x - pivot.x;
            float barrelZ = tip.z - pivot.z;
            if (new Vector2(barrelX, barrelZ).magnitude < MinBarrelLength) return 0f;

            float aimX = aim.x - pivot.x;
            float aimZ = aim.z - pivot.z;
            if (new Vector2(aimX, aimZ).magnitude < MinAimDistance) return 0f;

            float delta = Mathf.Atan2(aimX, aimZ) - Mathf.Atan2(barrelX, barrelZ);
            delta = Mathf.Atan2(Mathf.Sin(delta), Mathf.Cos(delta));

            float requested = delta;
            delta = Mathf.Clamp(delta, -WeaponAimLimit, WeaponAimLimit);

            // У препятствия ствол поднят — доворот к курсору гасим, иначе оружие
            // «летает» в попытке навестись сквозь упор. 04d:1377.
            delta *= 1f - Mathf.Clamp01(_obstructedBlend);

            // Остаток, который оружию не отдали, забирает корпус: ствол обязан
            // прийти в курсор, а выкручивать его в кисти дальше предела нельзя.
            float residual = requested - delta;
            WeaponConverge = delta;

            if (Mathf.Abs(delta) >= 0.0005f)
                _weapon.RotateAround(pivot, Vector3.up, delta * Mathf.Rad2Deg);

            return residual;
        }

        /// <summary>
        /// Разложить доворот по трём позвонкам, чтобы корпус разворачивался плавной
        /// дугой, а не одним шарниром. rotateApprovedTorsoTowardAim(), 04d:1257.
        /// </summary>
        /// <returns>Фактически применённый доворот, рад.</returns>
        private float RotateTorsoTowardAim(float angle)
        {
            float total = Mathf.Clamp(angle, -TorsoAimLimit, TorsoAimLimit);
            float share = total / TorsoBones.Length;
            if (Mathf.Abs(share) < 0.0005f) return 0f;

            Quaternion yaw = Quaternion.AngleAxis(share * Mathf.Rad2Deg, Vector3.up);

            int applied = 0;
            for (int i = 0; i < _torso.Length; i++)
            {
                if (_torso[i] == null) continue;

                // Мировой доворот: Transform сам пересчитает локальную ротацию.
                _torso[i].rotation = yaw * _torso[i].rotation;
                applied++;
            }

            return share * applied;
        }
    }
}
