#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Headless entry point for the deterministic client probes. It runs in an
    /// isolated project copy, records probe errors (the menu probes report rather
    /// than rethrow them), and returns a meaningful process exit code to CI.
    /// </summary>
    public static class RoaClientAuditRunner
    {
        private static readonly Type[] Probes =
        {
            typeof(RoaCharacterCreatorProbe),
            typeof(RoaMechanicsInventoryProbe),
            typeof(RoaProgressionProbe),
            typeof(RoaAnomalyVfxProbe),
            typeof(RealmOfAshes.Editor.RoaItemDataProbe),
            typeof(RealmOfAshes.Editor.RoaQuickbarProbe),
            typeof(RoaMinimapProbe),
            typeof(RoaRoofCutawayProbe),
            typeof(RoaFogProbe),
            typeof(RoaCombatFxProbe),
            typeof(RoaCombatConfirmationProbe),
            typeof(RoaCombatFlowProbe),
            typeof(RoaWeaponReadinessProbe),
            typeof(RoaWeaponAudioProbe),
            typeof(RoaTargetingFeedbackProbe),
            typeof(RoaMobileControlsProbe),
            typeof(RoaHudCanvasProbe),
            typeof(RoaApocalypseUiProbe),
            typeof(RoaHudReadabilityProbe),
            // Читаемость на настольном и мобильном альбомном экране: панели
            // обрезают текст молча, поэтому раскладка меряется отдельно.
            typeof(RoaMobileLayoutProbe),
            // Описание перка пишут в каталоге прогрессии, далеко от карточки, и лишняя
            // строка вылезает из неё молча: меряется настоящий экран создания персонажа.
            typeof(RoaCreatorCardLayoutProbe),
            // Вход, регистрация и выбор персонажа — первое, что видит игрок: тот же экран,
            // те же размеры и проверки, плюс длинная ошибка сервера и длинный список.
            typeof(RoaAuthStepsLayoutProbe),
            typeof(RoaUiPrefabProbe),
            typeof(RoaLightingProbe),
            typeof(RoaWeatherProbe),
            typeof(RoaGroundTexturesProbe),
            typeof(RoaGroundPrintsProbe),
            typeof(RoaWetWeatherProbe),
            typeof(RoaCameraProbe),
            typeof(RoaModelPrefabCatalogProbe),
            typeof(RoaVisualCohesionProbe),
            typeof(RoaMovementFxProbe),
            typeof(RoaLocomotionContactProbe),
            typeof(RoaFrozenBoneProbe),
            typeof(RoaRadioProbe),
            typeof(RoaNetworkActorMotionProbe),
            typeof(RoaOfflineResilienceProbe),
            typeof(RoaEnemyThreatTelegraphProbe),
            typeof(RoaNpcCombatBehaviorProbe),
            typeof(RoaNpcCombatCoordinationProbe),
            typeof(RoaSettlementLifeProbe),
            typeof(RoaJourneyFlowProbe),
            typeof(RoaMissionDirectorProbe),
            typeof(RoaEncounterLayoutProbe),
            typeof(RoaActorPresentationLodProbe),
            typeof(RoaWeaponCollisionProbe),
            typeof(RoaHitReactionProbe),
            typeof(RoaRemoteDeathProbe),
            typeof(RoaFirstRunCoachProbe),
            typeof(RoaCaravanDepartureCinematicProbe),
            typeof(RoaWorldActivityNavigationProbe),
            typeof(RoaActivityFeedbackProbe),
            typeof(RoaPipboyQuestSurfacesProbe),
            typeof(RoaEconomyFeedbackProbe),
            typeof(RoaBarterProbe),
            typeof(RoaGroundDressingProbe),
            typeof(RoaWorldZonesUiProbe),
            typeof(RoaZoneEdgeFrameProbe),
            typeof(RoaRadiationStormProbe),
            typeof(RoaSocialRoutingProbe),
            typeof(RoaPipboyClanStatusProbe),
            typeof(RoaKromkaSiegeUiProbe),
            typeof(RoaPersonalBaseResidentsProbe),
            typeof(Kromka.EditorTools.KromkaWorldSceneProbe)
        };

        public static bool IsRunning { get; private set; }

        public static async void Run()
        {
            if (IsRunning)
            {
                Debug.LogError("[UNITY CLIENT AUDIT] FAIL: audit is already running.");
                return;
            }
            IsRunning = true;
            ILogHandler previous = Debug.unityLogger.logHandler;
            var tracker = new ErrorTrackingLogHandler(previous);
            Debug.unityLogger.logHandler = tracker;
            string failure = string.Empty;
            try
            {
                foreach (Type probe in Probes)
                {
                    MethodInfo run = probe.GetMethod("Run", BindingFlags.Public
                        | BindingFlags.NonPublic | BindingFlags.Static);
                    if (run == null) throw new MissingMethodException(probe.FullName, "Run");
                    run.Invoke(null, null);
                }
                await RoaCharacterPreviewProbe.RunAsync();
                // Scene-based layer checks run after the preview has finished.
                RoaNetworkActorSurfaceProbe.Run();
                if (tracker.Failed) failure = tracker.FirstError;
            }
            catch (TargetInvocationException error)
            {
                failure = error.InnerException?.ToString() ?? error.ToString();
            }
            catch (Exception error)
            {
                failure = error.ToString();
            }
            finally
            {
                Debug.unityLogger.logHandler = previous;
                IsRunning = false;
            }

            if (!string.IsNullOrEmpty(failure))
            {
                Debug.LogError("[UNITY CLIENT AUDIT] FAIL: " + failure);
                EditorApplication.Exit(1);
                return;
            }

            Debug.Log("[UNITY CLIENT AUDIT] PASS: " + (Probes.Length + 2)
                + " deterministic editor probes completed.");
            EditorApplication.Exit(0);
        }

        private sealed class ErrorTrackingLogHandler : ILogHandler
        {
            private readonly ILogHandler _inner;
            public bool Failed { get; private set; }
            public string FirstError { get; private set; } = string.Empty;

            public ErrorTrackingLogHandler(ILogHandler inner)
            {
                _inner = inner;
            }

            public void LogFormat(LogType logType, UnityEngine.Object context,
                                  string format, params object[] args)
            {
                if (logType == LogType.Error || logType == LogType.Exception
                    || logType == LogType.Assert)
                {
                    Failed = true;
                    if (string.IsNullOrEmpty(FirstError))
                        FirstError = string.Format(format, args);
                }
                _inner.LogFormat(logType, context, format, args);
            }

            public void LogException(Exception exception, UnityEngine.Object context)
            {
                Failed = true;
                if (string.IsNullOrEmpty(FirstError)) FirstError = exception.ToString();
                _inner.LogException(exception, context);
            }
        }
    }
}
#endif
