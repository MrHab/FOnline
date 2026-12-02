#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    // One opt-in extension of the existing connected runner. All progression
    // comes from a fresh server-created character and the actual dialogue UI.
    public sealed partial class RoaConnectedEconomyJourneyDriver
    {
        Action<JObject> onboardingSelfObserver;
        GameObject onboardingSelectedBefore;
        bool onboardingOwnsSelection;

        void CleanupOnboardingProbe()
        {
            if (onboardingSelfObserver != null && bootstrap?.Socket != null)
                bootstrap.Socket.OnAuthoritativeSelf -= onboardingSelfObserver;
            onboardingSelfObserver = null;
            if (!onboardingOwnsSelection) return;
            if (pointerPlayer != null) pointerPlayer.SetVirtualMove(Vector2.zero);
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(onboardingSelectedBefore != null
                    && onboardingSelectedBefore.activeInHierarchy ? onboardingSelectedBefore : null);
            onboardingOwnsSelection = false;
        }

        static bool IsFirstStepProgress(JObject state, bool after)
        {
            string[] completed = (state?["completedTutorialSteps"] as JArray)?.Values<string>().ToArray()
                ?? Array.Empty<string>();
            return state != null && state["phase"]?.ToString() == "tutorial"
                && state["stepId"]?.ToString() == (after ? "inspection" : "contract")
                && completed.SequenceEqual(after ? new[] { "contract" } : Array.Empty<string>())
                && (state["completedMissionSteps"] as JArray)?.Count == 0
                && state["tutorialCompleted"]?.Value<bool>() == false
                && state["missionCompleted"]?.Value<bool>() == false;
        }

        Canvas OnboardingDialogueCanvas() => bootstrap.GetComponentsInChildren<Canvas>(false)
            .SingleOrDefault(value => value.name == "DialogueCanvas" && value.isActiveAndEnabled);

        Button OnboardingActionButton()
        {
            string caption = request["onboardingStep"]?["button"]?.ToString();
            var canvas = OnboardingDialogueCanvas();
            return canvas == null ? null : canvas.GetComponentsInChildren<Button>(false)
                .SingleOrDefault(value => value.name == "Action" && value.isActiveAndEnabled && value.interactable
                    && value.GetComponentsInChildren<Text>(false).Any(text => text.text == caption));
        }

        Button OnboardingCloseButton() => OnboardingDialogueCanvas()?.GetComponentsInChildren<Button>(false)
            .SingleOrDefault(value => value.name == "Close" && value.isActiveAndEnabled && value.interactable);

        IEnumerator OnboardingFirstStep()
        {
            report["setup"] = "Fresh HTTP-registered account and normal server-created character. No location, inventory or onboarding progression was seeded; only disposable token/lease cleanup and the runner's declared quiet-world fixture apply.";
            report["openingFixture"] = request["openingFixture"]?.DeepClone();
            report["onboardingCoverage"] = request["onboardingCoverage"]?.DeepClone();
            string fixtureDeviceId = request["fixtureDeviceId"]?.ToString();
            var actualAuth = typeof(RoaGameBootstrap).GetField("_auth", Hidden)?.GetValue(bootstrap)
                as RealmOfAshes.Net.RoaAuthClient;
            bool ownedDeviceVerified = !string.IsNullOrWhiteSpace(fixtureDeviceId)
                && actualAuth?.DeviceId == fixtureDeviceId
                && PlayerPrefs.GetString("roa.deviceId", string.Empty) == fixtureDeviceId;
            // The identifier belongs only in the ephemeral runner request.
            // Reports prove identity alignment without exposing any device ID.
            report["onboardingOwnedFixtureDeviceApplied"] = ownedDeviceVerified;
            Require(ownedDeviceVerified, "The live AuthClient did not use the owned disposable fixture device.");
            Require(bootstrap.Socket.Session.LocationId == "tutorialCaravanYard", "Fresh admission bypassed the tutorial yard.");
            Require(IsFirstStepProgress(bootstrap.Socket.Session.Self["kromkaOnboarding"] as JObject, false),
                "Onboarding fixture is not a genuinely fresh contract step.");
            var coach = bootstrap.GetComponent<RoaKromkaOnboarding>();
            Require(coach != null, "Actual onboarding controller is missing.");
            yield return Wait(() => coach.HasReceivedState && coach.IsActive && coach.Phase == "tutorial"
                && coach.StepId == "contract", "fresh authoritative tutorial HUD");
            report["onboardingBefore"] = bootstrap.Socket.Session.Self["kromkaOnboarding"].DeepClone();
            report["onboardingRuntimeMobileInput"] = bootstrap.Combat.MobileInputMode;
            Require(bootstrap.Combat.MobileInputMode == (request["forceMobile"]?.Value<bool>() == true),
                "The requested real desktop/mobile input role was not applied.");

            string requiredNpc = request["onboardingStep"]?["npcId"]?.ToString();
            Require(requiredNpc == "yard_contract_clerk", "This bounded stage only accepts the current first tutorial clerk.");
            yield return Wait(() => Actor(row => row["kromkaOnboardingNpcId"]?.ToString() == requiredNpc) != null,
                "visible authoritative first-step clerk", 40);
            JObject actor = Actor(row => row["kromkaOnboardingNpcId"]?.ToString() == requiredNpc);
            string actorId = actor["id"]?.ToString();
            Require(!string.IsNullOrEmpty(actorId) && actor["dead"]?.Value<bool>() != true,
                "The actual first-step clerk is unavailable.");
            report["npcId"] = actorId;
            report["onboardingActorBeforeApproach"] = actor.DeepClone();
            Vector3 began = bootstrap.Interaction.Player.transform.position;
            onboardingSelectedBefore = EventSystem.current?.currentSelectedGameObject;
            onboardingOwnsSelection = true;
            yield return MoveNear(() => Actor(row => row["id"]?.ToString() == actorId), 2.5f);
            Vector3 reached = bootstrap.Interaction.Player.transform.position;
            float walked = Vector2.Distance(new Vector2(began.x, began.z), new Vector2(reached.x, reached.z));
            report["onboardingActualMovement"] = new JObject { ["fromX"] = began.x, ["fromZ"] = began.z,
                ["toX"] = reached.x, ["toZ"] = reached.z, ["displacementMetres"] = walked,
                ["source"] = "Actual live player controller before/after MoveNear; no teleport or save placement" };
            Require(walked > 1f, "The fresh opening did not exercise actual walking to the clerk.");
            JObject movementAck = null;
            bootstrap.Interaction.Player.SendStateImmediately(value => movementAck = value);
            yield return Wait(() => movementAck != null, "actual first-step movement flush ACK");
            Require(movementAck["ok"]?.Value<bool>() != false && movementAck["self"] is JObject,
                "The server did not acknowledge the actual clerk approach.");
            report["approachMovementAck"] = movementAck.DeepClone();
            bool selectable = bootstrap.Enemies.TryFindInteractable(bootstrap.Interaction.Player.transform.position,
                bootstrap.Interaction.ActorRange, out JObject candidate, out Vector3 position);
            report["onboardingInteractionBeforeTrigger"] = new JObject { ["selectable"] = selectable,
                ["candidate"] = candidate?.DeepClone(),
                ["distance"] = Vector3.Distance(position, bootstrap.Interaction.Player.transform.position) };
            Require(selectable && candidate?["id"]?.ToString() == actorId,
                "The actually reached clerk is not the current interactable actor.");
            bootstrap.Interaction.TriggerInteract();
            yield return Wait(() => bootstrap.Interaction.NpcOpen && bootstrap.Interaction.NpcId == actorId
                && bootstrap.Interaction.NpcOnboarding() != null && OnboardingActionButton() != null,
                "actual onboarding dialogue and its first-step button");
            Require(bootstrap.Interaction.NpcOnboarding().Title == request["onboardingStep"]?["title"]?.ToString(),
                "Dialogue does not present the current server-authored contract.");
            Step("fresh contract dialogue", "actual initial admission -> MoveNear -> movement ACK -> TriggerInteract -> RoaDialogueCanvas action");
            yield return Capture("onboarding-contract-ready");
            // Capture restores its viewport/camera/scalers. Click only after
            // ordinary native-window layout has settled, using global hits.
            yield return null; yield return null;
            Canvas.ForceUpdateCanvases();
            JObject actionSelf = null;
            onboardingSelfObserver = self => {
                if (IsFirstStepProgress(self?["kromkaOnboarding"] as JObject, true))
                    actionSelf = (JObject)self.DeepClone();
            };
            bootstrap.Socket.OnAuthoritativeSelf += onboardingSelfObserver;
            yield return ClickOnboardingWhenReady(OnboardingActionButton, "contract");
            // No test RPC submits sign_contract. The real button callback sends
            // kromkaOnboardingAction and runtime ApplyGameplayAck publishes self.
            yield return Wait(() => actionSelf != null && IsFirstStepProgress(
                bootstrap.Socket.Session.Self["kromkaOnboarding"] as JObject, true),
                "real dialogue action ACK-backed authoritative contract advancement", 22);
            report["onboardingActionAuthoritativeSelf"] = actionSelf;
            bootstrap.Socket.OnAuthoritativeSelf -= onboardingSelfObserver;
            onboardingSelfObserver = null;
            yield return Request("state", new JObject { ["profileOnly"] = true });
            JObject independentSelf = ack?["self"] as JObject;
            Require(ack?["ok"]?.Value<bool>() != false && independentSelf != null,
                "Independent server state ACK omitted its own authoritative self snapshot.");
            Require(IsFirstStepProgress(independentSelf["kromkaOnboarding"] as JObject, true)
                && IsFirstStepProgress(bootstrap.Socket.Session.Self["kromkaOnboarding"] as JObject, true),
                "Independent server state did not confirm the partial tutorial progress.");
            report["onboardingIndependentStateAck"] = ack.DeepClone();
            yield return Wait(() => coach.IsActive && coach.StepId == "inspection", "actual next-objective HUD");
            yield return ClickOnboardingWhenReady(OnboardingCloseButton, "close-dialogue");
            yield return Wait(() => !bootstrap.Interaction.NpcOpen, "actual dialogue close button");
            yield return null; yield return null;
            Canvas.ForceUpdateCanvases();
            MeasureOnboardingHudCapture(false, Screen.width, Screen.height, null);
            yield return Capture("onboarding-next-objective");
            report["onboardingAfter"] = bootstrap.Socket.Session.Self["kromkaOnboarding"].DeepClone();
            report["onboardingCoverage"]["tutorial"]["contract"] = "PASS_SCOPED_FIRST_UI_STEP";
            Step("contract accepted; partial tutorial remains", "actual global topmost UI pointer click -> real onboarding ACK/self -> independent state -> next HUD; full tutorial/prologue NOT_RUN");
            CleanupOnboardingProbe();
        }

        IEnumerator ClickOnboardingWhenReady(Func<Button> currentButton, string action)
        {
            // Refresh can replace a row in Update, before its new Graphic has
            // acquired a native render depth. Observe the real global hit;
            // never bypass the mask, raycaster or the existing strict click.
            float started = Time.realtimeSinceStartup;
            int waitedFrames = 0;
            var rows = report["onboardingPointerReadiness"] as JArray;
            if (rows == null) report["onboardingPointerReadiness"] = rows = new JArray();
            var evidence = new JObject { ["action"] = action, ["timeoutSeconds"] = 3,
                ["status"] = "WAITING", ["source"] = "Current actual widget and EventSystem.RaycastAll; no pointer dispatch until globally topmost" };
            rows.Add(evidence);
            while (true)
            {
                Button button = currentButton();
                JObject observation = ObserveOnboardingPointer(button, out bool ready);
                float elapsed = Time.realtimeSinceStartup - started;
                observation["waitedFrames"] = waitedFrames;
                observation["elapsedMs"] = elapsed * 1000f;
                evidence["lastObservation"] = observation;
                evidence["waitedFrames"] = waitedFrames;
                if (ready && elapsed < 3f)
                {
                    evidence["readyObservation"] = observation.DeepClone();
                    // No yield between readiness and strict native dispatch:
                    // both checks refer to this same actual Button instance.
                    ClickOnboardingWidget(button, action);
                    evidence["status"] = "READY_AND_STRICT_POINTER_CLICK_DISPATCHED";
                    yield break;
                }
                if (!ready && evidence["firstFalseObservation"] == null)
                    evidence["firstFalseObservation"] = observation.DeepClone();
                if (elapsed >= 3f)
                {
                    evidence["status"] = "TIMEOUT";
                    throw new TimeoutException("Actual onboarding global pointer readiness timed out: " + action
                        + "; top=" + observation["topGlobalObject"] + "; depth=" + observation["depth"]
                        + "; cull=" + observation["cull"] + "; maskValid=" + observation["maskValid"]);
                }
                waitedFrames++;
                yield return null;
            }
        }

        JObject ObserveOnboardingPointer(Button button, out bool ready)
        {
            ready = false;
            var observed = new JObject { ["frame"] = Time.frameCount,
                ["screenWidth"] = Screen.width, ["screenHeight"] = Screen.height,
                ["buttonPresent"] = button != null, ["active"] = button != null && button.isActiveAndEnabled,
                ["interactable"] = button != null && button.IsInteractable(),
                ["buttonIdentity"] = button != null ? button.GetEntityId().ToString() : null,
                ["eventSystemPresent"] = EventSystem.current != null, ["ready"] = false,
                ["depth"] = JValue.CreateNull(), ["cull"] = JValue.CreateNull(),
                ["raycastTarget"] = false, ["maskValid"] = false, ["topGlobalObject"] = "" };
            if (button == null) return observed;
            Canvas canvas = button.GetComponentInParent<Canvas>();
            observed["canvasPresent"] = canvas != null;
            if (canvas == null) return observed;
            Camera eventCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var rect = (RectTransform)button.transform;
            Vector2 point = RectTransformUtility.WorldToScreenPoint(eventCamera, rect.TransformPoint(rect.rect.center));
            bool inFrame = point.x > 0f && point.x < Screen.width && point.y > 0f && point.y < Screen.height;
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            var masks = new JArray();
            bool maskValid = true;
            foreach (RectMask2D mask in rect.GetComponentsInParent<RectMask2D>(false))
            {
                bool allCorners = corners.All(corner => {
                    Vector3 local = mask.rectTransform.InverseTransformPoint(corner);
                    return mask.rectTransform.rect.Contains(new Vector2(local.x, local.y));
                });
                if (mask.isActiveAndEnabled) maskValid &= allCorners;
                masks.Add(new JObject { ["name"] = mask.name, ["active"] = mask.isActiveAndEnabled,
                    ["containsAllButtonCorners"] = allCorners,
                    ["width"] = mask.rectTransform.rect.width, ["height"] = mask.rectTransform.rect.height });
            }
            Graphic graphic = button.targetGraphic;
            observed["pointX"] = point.x; observed["pointY"] = point.y;
            observed["nativeCentreInFrame"] = inFrame;
            observed["buttonRectWidth"] = rect.rect.width; observed["buttonRectHeight"] = rect.rect.height;
            observed["canvasScale"] = canvas.scaleFactor; observed["canvasRenderMode"] = canvas.renderMode.ToString();
            Vector2 viewport = ((RectTransform)canvas.transform).rect.size * canvas.scaleFactor;
            observed["canvasViewportWidth"] = viewport.x; observed["canvasViewportHeight"] = viewport.y;
            observed["graphicPresent"] = graphic != null;
            observed["depth"] = graphic != null ? (JToken)graphic.depth : JValue.CreateNull();
            observed["cull"] = graphic != null ? (JToken)graphic.canvasRenderer.cull : JValue.CreateNull();
            observed["raycastTarget"] = graphic != null && graphic.raycastTarget;
            observed["maskValid"] = maskValid; observed["masks"] = masks;
            if (EventSystem.current == null) return observed;
            var data = new PointerEventData(EventSystem.current) { position = point, pressPosition = point,
                button = PointerEventData.InputButton.Left, clickCount = 1, eligibleForClick = true };
            var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(data, hits);
            Button top = hits.Count > 0 ? hits[0].gameObject.GetComponentInParent<Button>() : null;
            observed["globalRaycastHitCount"] = hits.Count;
            observed["topGlobalObject"] = hits.FirstOrDefault().gameObject?.name ?? "";
            observed["topGlobalButton"] = top?.name ?? "";
            observed["topButtonIdentity"] = top != null ? top.GetEntityId().ToString() : null;
            ready = button.isActiveAndEnabled && button.IsInteractable() && inFrame && maskValid
                && graphic != null && graphic.raycastTarget && graphic.depth >= 0 && !graphic.canvasRenderer.cull && top == button;
            observed["ready"] = ready;
            return observed;
        }

        void ClickOnboardingWidget(Button button, string action)
        {
            Require(button != null && button.isActiveAndEnabled && button.IsInteractable(), "Actual onboarding button unavailable: " + action);
            var system = EventSystem.current;
            Require(system != null, "Global EventSystem is missing.");
            var canvas = button.GetComponentInParent<Canvas>();
            Camera eventCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector2 point = RectTransformUtility.WorldToScreenPoint(eventCamera,
                ((RectTransform)button.transform).TransformPoint(((RectTransform)button.transform).rect.center));
            Require(point.x > 0f && point.x < Screen.width && point.y > 0f && point.y < Screen.height,
                "Actual onboarding button centre is outside the native window: " + action);
            var data = new PointerEventData(system) { position = point, pressPosition = point,
                button = PointerEventData.InputButton.Left, clickCount = 1, eligibleForClick = true };
            var hits = new List<RaycastResult>(); system.RaycastAll(data, hits);
            Button top = hits.Count > 0 ? hits[0].gameObject.GetComponentInParent<Button>() : null;
            var rows = report["onboardingPointerClicks"] as JArray;
            if (rows == null) report["onboardingPointerClicks"] = rows = new JArray();
            var evidence = new JObject { ["action"] = action, ["pointX"] = point.x, ["pointY"] = point.y,
                ["screenWidth"] = Screen.width, ["screenHeight"] = Screen.height,
                ["globalRaycastHitCount"] = hits.Count, ["topGlobalObject"] = hits.FirstOrDefault().gameObject?.name ?? "",
                ["topGlobalButton"] = top?.name ?? "", ["expectedButton"] = button.name,
                ["source"] = "EventSystem.RaycastAll across every active raycaster, then native IPointerDown/Up/Click handlers; no direct onClick fallback" };
            rows.Add(evidence);
            Require(top == button, "The actual onboarding action is covered or not globally clickable: " + action);
            data.pointerCurrentRaycast = data.pointerPressRaycast = hits[0];
            GameObject pressed = ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, data, ExecuteEvents.pointerDownHandler);
            Require(pressed == button.gameObject, "Pointer down did not reach the real onboarding button.");
            data.pointerPress = pressed; data.rawPointerPress = hits[0].gameObject;
            ExecuteEvents.Execute(button.gameObject, data, ExecuteEvents.pointerUpHandler);
            GameObject clicked = ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, data, ExecuteEvents.pointerClickHandler);
            Require(clicked == button.gameObject, "Pointer click did not reach the real onboarding button.");
            evidence["pointerDispatch"] = "actual Button IPointerDown/Up/Click handlers";
        }

        void MeasureOnboardingCaptureUi(string label, bool mobile, int width, int height, Camera camera)
        {
            if (request["stage"]?.ToString() != "onboardingFirstStep") return;
            if (label == "onboarding-next-objective")
            {
                MeasureOnboardingHudCapture(mobile, width, height, camera);
                return;
            }
            if (label != "onboarding-contract-ready") return;
            var button = OnboardingActionButton();
            Require(button != null, "The live first-step button disappeared from the settled capture.");
            var rect = (RectTransform)button.transform;
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            var points = corners.Select(value => RectTransformUtility.WorldToScreenPoint(camera, value)).ToArray();
            float left = points.Min(value => value.x), right = points.Max(value => value.x);
            float bottom = points.Min(value => value.y), top = points.Max(value => value.y);
            bool inFrame = left >= 0f && right <= width && bottom >= 0f && top <= height;
            // A parent RectMask2D can clip an apparently in-frame card. Test
            // corners in every active viewport, not merely its screen bounds.
            bool unclipped = rect.GetComponentsInParent<RectMask2D>(false).All(mask => corners.All(corner => {
                Vector3 local = mask.rectTransform.InverseTransformPoint(corner);
                return mask.rectTransform.rect.Contains(new Vector2(local.x, local.y));
            }));
            var caption = button.GetComponentsInChildren<Text>(false)
                .Single(value => value.text == request["onboardingStep"]?["button"]?.ToString());
            float scale = button.GetComponentInParent<Canvas>().scaleFactor;
            bool captionFits = caption.preferredWidth <= caption.rectTransform.rect.width + .01f
                && caption.preferredHeight <= caption.rectTransform.rect.height + .01f;
            float renderedFont = caption.resizeTextForBestFit ? caption.cachedTextGenerator.fontSizeUsedForBestFit : caption.fontSize;
            var rows = report["onboardingUiMeasurements"] as JArray;
            if (rows == null) report["onboardingUiMeasurements"] = rows = new JArray();
            rows.Add(new JObject { ["label"] = label, ["mobileCapture"] = mobile,
                ["width"] = width, ["height"] = height, ["buttonWidthPixels"] = right - left,
                ["buttonHeightPixels"] = top - bottom, ["physicalFontPixels"] = renderedFont * scale,
                ["insideFrame"] = inFrame, ["unclippedByScrollViewport"] = unclipped,
                ["captionFits"] = captionFits, ["touchHeightAtLeast44Pixels"] = top - bottom >= 44f,
                ["fontAtLeast14Pixels"] = renderedFont * scale >= 14f,
                ["qualityAcceptance"] = "NOT_ACCEPTED_BY_THIS_FUNCTIONAL_PROBE; dimensions recorded for critic review",
                ["source"] = "Actual settled native widgets and render-camera projection; no state injection or layout-formula oracle" });
            Require(inFrame && unclipped && captionFits, "The actual first-step action is clipped at the captured viewport.");
        }

        void MeasureOnboardingHudCapture(bool mobile, int width, int height, Camera camera)
        {
            var coach = bootstrap.GetComponent<RoaKromkaOnboarding>();
            var lesson = coach.GetComponentsInChildren<RectTransform>(false)
                .Single(value => value.name == "OnboardingPanel");
            Rect Bounds(RectTransform target)
            {
                var corners = new Vector3[4]; target.GetWorldCorners(corners);
                var points = corners.Select(value => RectTransformUtility.WorldToScreenPoint(camera, value)).ToArray();
                return Rect.MinMaxRect(points.Min(value => value.x), height - points.Max(value => value.y),
                    points.Max(value => value.x), height - points.Min(value => value.y));
            }
            JObject Box(Rect rect) => new JObject { ["x"] = rect.x, ["y"] = rect.y,
                ["width"] = rect.width, ["height"] = rect.height };
            Rect lessonBounds = Bounds(lesson);
            Rect? HudBounds(string name)
            {
                var panel = bootstrap.HudCanvas.GetComponentsInChildren<RectTransform>(false)
                    .FirstOrDefault(value => value.name == name);
                return panel != null ? (Rect?)Bounds(panel) : null;
            }
            Rect? statusBounds = HudBounds("PlayerStatus"), mapBounds = HudBounds("Minimap");
            bool Overlap(Rect a, Rect b) => Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin) > 1f
                && Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin) > 1f;
            var occupied = new List<Rect>(); bootstrap.HudCanvas.CollectOccupiedScreenRects(occupied);
            float offset = Screen.height - height;
            for (int i = 0; i < occupied.Count; i++)
            { Rect value = occupied[i]; value.y -= offset; occupied[i] = value; }
            var collisions = occupied.Where(value => value.Overlaps(lessonBounds)
                && Mathf.Min(value.xMax, lessonBounds.xMax) - Mathf.Max(value.xMin, lessonBounds.xMin) > 1f
                && Mathf.Min(value.yMax, lessonBounds.yMax) - Mathf.Max(value.yMin, lessonBounds.yMin) > 1f).ToArray();
            var controls = bootstrap.GetComponent<RoaMobileControlsCanvas>();
            var buttons = new JArray();
            var actions = new JArray();
            var row = new JObject { ["mobileCapture"] = mobile, ["runtimeMobileInput"] = bootstrap.Combat.MobileInputMode,
                ["presentation"] = camera == null ? "native_screen_space_overlay" : "render_target_capture",
                ["width"] = width, ["height"] = height, ["lesson"] = Box(lessonBounds),
                ["playerStatus"] = statusBounds.HasValue ? Box(statusBounds.Value) : null,
                ["minimap"] = mapBounds.HasValue ? Box(mapBounds.Value) : null,
                ["occupied"] = new JArray(occupied.Select(Box)), ["collisions"] = new JArray(collisions.Select(Box)),
                ["navigationTargets"] = buttons, ["actionTargets"] = actions, ["joystickVisible"] = controls.JoystickVisible,
                ["source"] = "Actual projected live widget corners, global EventSystem hits and native pointer down/up; no direct callbacks, UI relocation or state injection by this measurement",
                ["limits"] = "Navigation hit testing does not activate its panels. This is Editor input dispatch, not physical touchscreen validation." };
            var rows = report["onboardingHudMeasurements"] as JArray;
            if (rows == null) report["onboardingHudMeasurements"] = rows = new JArray();
            rows.Add(row);
            if (bootstrap.Combat.MobileInputMode)
            {
                Require(controls.Visible, "Actual mobile navigation is absent after the dialogue closes.");
                foreach (string id in new[] { "Inventory", "Map", "Pipboy", "Menu" })
                {
                    var control = controls.GetComponentsInChildren<RoaMobileControlPress>(false).Single(value => value.name == id);
                    var bounds = Bounds((RectTransform)control.transform);
                    var caption = control.GetComponentInChildren<Text>();
                    float renderedFont = caption.resizeTextForBestFit ? caption.cachedTextGenerator.fontSizeUsedForBestFit : caption.fontSize;
                    float fontPixels = renderedFont * caption.canvas.scaleFactor;
                    var samples = new JArray();
                    var button = new JObject { ["id"] = id, ["bounds"] = Box(bounds), ["fontPixels"] = fontPixels,
                        ["captionPreferredWidth"] = caption.preferredWidth, ["captionPreferredHeight"] = caption.preferredHeight,
                        ["captionBoxWidth"] = caption.rectTransform.rect.width, ["captionBoxHeight"] = caption.rectTransform.rect.height,
                        ["captionFits"] = caption.preferredWidth <= caption.rectTransform.rect.width + .1f
                            && caption.preferredHeight <= caption.rectTransform.rect.height + .1f,
                        ["pointerSamples"] = samples };
                    buttons.Add(button);
                    Require(!statusBounds.HasValue || !Overlap(bounds, statusBounds.Value),
                        "The actual mobile navigation visually overlaps PlayerStatus: " + id);
                    foreach (Vector2 sample in new[] { bounds.center, new Vector2(bounds.xMin + 5f, bounds.yMin + 5f),
                        new Vector2(bounds.xMax - 5f, bounds.yMin + 5f), new Vector2(bounds.xMin + 5f, bounds.yMax - 5f),
                        new Vector2(bounds.xMax - 5f, bounds.yMax - 5f) })
                    {
                        var data = new PointerEventData(EventSystem.current) { pointerId = -1,
                            position = new Vector2(sample.x, height - sample.y), button = PointerEventData.InputButton.Left };
                        var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(data, hits);
                        var actual = hits.Count > 0 ? hits[0].gameObject.GetComponentInParent<RoaMobileControlPress>() : null;
                        bool blocksWorldTouch = (bool)typeof(RoaMobileControls).GetMethod("TouchHitsUi", Hidden)
                            .Invoke(bootstrap.MobileControls, new object[] { data.position });
                        samples.Add(new JObject { ["x"] = sample.x, ["y"] = sample.y,
                            ["topObject"] = hits.Count > 0 ? hits[0].gameObject.name : null,
                            ["topControl"] = actual != null ? actual.name : null, ["expectedControlReached"] = actual == control,
                            ["freshPointBlocksWorldTouch"] = blocksWorldTouch });
                        Require(actual == control, "The mobile navigation is intercepted by another actual UI widget: " + id);
                        Require(blocksWorldTouch, "A current mobile UI touch is admitted to world movement: " + id);
                        data.pointerCurrentRaycast = hits[0];
                        GameObject pressed = ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, data, ExecuteEvents.pointerDownHandler);
                        Require(pressed == control.gameObject && control.IsPressed, "Mobile navigation pointer down was not delivered: " + id);
                        ExecuteEvents.Execute(control.gameObject, data, ExecuteEvents.pointerUpHandler);
                        Require(!control.IsPressed, "Mobile navigation pointer up left a held control: " + id);
                    }
                    Require(bounds.xMin >= 0f && bounds.yMin >= 0f && bounds.xMax <= width && bounds.yMax <= height,
                        "The mobile navigation is outside the viewport: " + id);
                    Require(bounds.width >= 44f && bounds.height >= 44f && fontPixels >= 13.99f,
                        "The actual mobile navigation targets or labels are too small: " + id);
                    Require(button["captionFits"].Value<bool>(), "The mobile navigation caption is clipped: " + id);
                }
                foreach (var control in controls.GetComponentsInChildren<RoaMobileControlPress>(false)
                    .Where(value => !new[] { "Inventory", "Map", "Pipboy", "Menu" }.Contains(value.name)))
                {
                    Rect bounds = Bounds((RectTransform)control.transform);
                    var samples = new JArray();
                    actions.Add(new JObject { ["id"] = control.name, ["bounds"] = Box(bounds),
                        ["pointerSamples"] = samples, ["actionInvoked"] = false });
                    Require(!mapBounds.HasValue || !Overlap(bounds, mapBounds.Value),
                        "The actual action target visually overlaps the minimap: " + control.name);
                    foreach (Vector2 sample in new[] { bounds.center, new Vector2(bounds.xMin + 5f, bounds.yMin + 5f),
                        new Vector2(bounds.xMax - 5f, bounds.yMin + 5f), new Vector2(bounds.xMin + 5f, bounds.yMax - 5f),
                        new Vector2(bounds.xMax - 5f, bounds.yMax - 5f) })
                    {
                        var data = new PointerEventData(EventSystem.current) {
                            position = new Vector2(sample.x, height - sample.y) };
                        var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(data, hits);
                        var actual = hits.Count > 0 ? hits[0].gameObject.GetComponentInParent<RoaMobileControlPress>() : null;
                        samples.Add(new JObject { ["x"] = sample.x, ["y"] = sample.y,
                            ["topObject"] = hits.Count > 0 ? hits[0].gameObject.name : null,
                            ["topControl"] = actual != null ? actual.name : null, ["expectedControlReached"] = actual == control });
                        Require(actual == control, "An actual action target is obscured by other UI: " + control.name);
                    }
                    Require(bounds.xMin >= 0f && bounds.yMin >= 0f && bounds.xMax <= width && bounds.yMax <= height
                        && bounds.width >= 44f && bounds.height >= 44f, "An actual action target is outside the viewport or too small: " + control.name);
                }
            }
            Require(collisions.Length == 0, "The actual lesson still overlaps an occupied HUD or mobile control.");
            MeasureOnboardingLessonScroll(coach, row, mobile, width, height, camera, Bounds);
        }

        void MeasureOnboardingLessonScroll(RoaKromkaOnboarding coach, JObject row, bool mobile,
            int width, int height, Camera camera, Func<RectTransform, Rect> bounds)
        {
            var scroll = coach.GetComponentsInChildren<ScrollRect>(false).Single();
            var evidence = new JObject { ["contentHeight"] = scroll.content.rect.height,
                ["viewportHeight"] = scroll.viewport.rect.height,
                ["path"] = "Actual global raycast -> ScrollRect initialize/begin/drag/end handlers; no lesson text or gameplay state injection" };
            row["lessonScroll"] = evidence;
            bool overflow = scroll.content.rect.height > scroll.viewport.rect.height + 1f;
            evidence["overflow"] = overflow;
            if (!overflow) return;
            Require(scroll.verticalScrollbar != null && scroll.verticalScrollbar.gameObject.activeInHierarchy,
                "The overflowing lesson does not expose its actual scrollbar.");
            float originalPosition = scroll.verticalNormalizedPosition;
            try
            {
                Rect viewport = bounds(scroll.viewport);
                var samples = new JArray(); evidence["gestures"] = samples;
                for (int i = 0; i < 8 && scroll.verticalNormalizedPosition > .01f; i++)
                {
                    var data = new PointerEventData(EventSystem.current) { pointerId = -1,
                        position = new Vector2(viewport.center.x, height - viewport.yMax + 12f),
                        button = PointerEventData.InputButton.Left };
                    var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(data, hits);
                    var actual = hits.Count > 0 ? hits[0].gameObject.GetComponentInParent<ScrollRect>() : null;
                    samples.Add(new JObject { ["topObject"] = hits.Count > 0 ? hits[0].gameObject.name : null,
                        ["actualScrollReached"] = actual == scroll });
                    Require(actual == scroll, "A different UI widget intercepts the actual lesson scroll gesture.");
                    Require((bool)typeof(RoaMobileControls).GetMethod("TouchHitsUi", Hidden)
                        .Invoke(bootstrap.MobileControls, new object[] { data.position }),
                        "The actual lesson scroll point is admitted to world movement.");
                    data.pressPosition = data.position; data.pointerCurrentRaycast = hits[0];
                    data.pointerPressRaycast = hits[0]; data.pointerDrag = scroll.gameObject;
                    ExecuteEvents.Execute(scroll.gameObject, data, ExecuteEvents.initializePotentialDrag);
                    ExecuteEvents.Execute(scroll.gameObject, data, ExecuteEvents.beginDragHandler);
                    data.position += Vector2.up * Mathf.Max(32f, viewport.height - 24f);
                    ExecuteEvents.Execute(scroll.gameObject, data, ExecuteEvents.dragHandler);
                    ExecuteEvents.Execute(scroll.gameObject, data, ExecuteEvents.endDragHandler);
                    Canvas.ForceUpdateCanvases();
                }
                evidence["bottomPosition"] = scroll.verticalNormalizedPosition;
                Require(scroll.verticalNormalizedPosition < .01f, "The actual lesson drag did not reach the remaining text.");
                if (camera == null) return; // Native overlay input/geometry proof has no offscreen render target.
                var target = camera.targetTexture;
                Require(target != null && target.width == width && target.height == height, "Lesson capture target changed.");
                var previous = RenderTexture.active;
                var image = new Texture2D(width, height, TextureFormat.RGB24, false);
                try
                {
                    if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null)
                        UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(camera,
                            new UnityEngine.Rendering.RenderPipeline.StandardRequest { destination = target });
                    else camera.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                    string file = System.IO.Path.Combine(request["output"].ToString(),
                        "onboarding-lesson-bottom" + (mobile ? "-mobile.png" : "-desktop.png"));
                    System.IO.File.WriteAllBytes(file, image.EncodeToPNG());
                    evidence["bottomImage"] = file;
                }
                finally { RenderTexture.active = previous; UnityEngine.Object.Destroy(image); }
            }
            finally
            {
                scroll.StopMovement(); scroll.verticalNormalizedPosition = originalPosition;
                Canvas.ForceUpdateCanvases();
            }
        }
    }
}
#endif
