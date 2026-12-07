using System;
using System.Linq;
using Reinforce.Integration;
using Reinforce.Training;
using ReinProject.Landscape;
using UnityEngine;

namespace Reinforce.LearningIntegration
{
    [DisallowMultipleComponent]
    public sealed class TeamDemoPresentation : MonoBehaviour
    {
        [SerializeField] private ArenaSpectatorCamera spectator;
        [SerializeField] private Color teamAColor, teamBColor, visorColor;

        private TeamArenaSession arena;
        private PlayerCombatIntegration[] combatants;
        private float? previousTimeScale;
        private double showResultUntil;
        private string resultText;
        private int winsA, winsB;

        public bool ShowingResult => Time.unscaledTimeAsDouble < showResultUntil;

        public void Bind(TeamArenaSession session)
        {
            if (!spectator) throw new InvalidOperationException("Assign the demo spectator camera.");
            combatants = session.GetComponentsInChildren<PlayerCombatIntegration>();
            if (combatants.Length != 6 || combatants.Count(c => c.Actor.TeamId == 1) != 3 ||
                combatants.Count(c => c.Actor.TeamId == 2) != 3)
                throw new InvalidOperationException("The demo needs three combatants for each spectator team.");

            var colors = new MaterialPropertyBlock();
            foreach (var combatant in combatants)
            {
                SetColor(combatant, "Visual", combatant.Actor.TeamId == 1 ? teamAColor : teamBColor, colors);
                SetColor(combatant, "Visor", visorColor, colors);
            }

            previousTimeScale = Time.timeScale;
            Time.timeScale = 1f;
            arena = session;
        }

        private static void SetColor(PlayerCombatIntegration combatant, string part, Color color, MaterialPropertyBlock colors)
        {
            var target = combatant.transform.Find(part);
            if (!target || !target.TryGetComponent(out Renderer renderer))
                throw new InvalidOperationException($"Missing demo renderer {part} on {combatant.name}.");
            renderer.GetPropertyBlock(colors);
            colors.SetColor("_BaseColor", color);
            colors.SetColor("_Color", color);
            renderer.SetPropertyBlock(colors);
        }

        public void ShowResult(TeamRoundRecord result)
        {
            if (result.outcome == nameof(TeamOutcome.FirstWins)) { winsA++; resultText = "Team A wins"; }
            else if (result.outcome == nameof(TeamOutcome.SecondWins)) { winsB++; resultText = "Team B wins"; }
            else resultText = "Draw";
            if (arena.DemoCapture.ScoreOutcome != TeamOutcome.Running) resultText += " by capture points";
            showResultUntil = Time.unscaledTimeAsDouble + 3d;
        }

        private void OnGUI()
        {
            if (!arena) return;
            bool result = ShowingResult;
            double seconds = Math.Max(0, Math.Ceiling(TeamTactics.MatchSeconds - arena.Elapsed));
            var remaining = TimeSpan.FromSeconds(seconds);
            var target = spectator.CurrentTarget;
            string view = target ? $"Following {target.transform.parent.name}" : "Overview";

            GUILayout.BeginArea(new Rect(14, 14, 325, 140), GUI.skin.box);
            GUILayout.Label($"Round {arena.RoundNumber}   |   {remaining.Minutes:00}:{remaining.Seconds:00}   |   {view}");
            GUILayout.BeginHorizontal();
            Color previousColor = GUI.contentColor;
            GUI.contentColor = teamAColor;
            GUILayout.Label($"A  {Alive(1)}/3 alive  ·  {winsA} wins");
            GUI.contentColor = teamBColor;
            GUILayout.Label($"B  {Alive(2)}/3 alive  ·  {winsB} wins");
            GUI.contentColor = previousColor;
            GUILayout.EndHorizontal();
            if (result) GUILayout.Label($"{resultText}  ·  Next round shortly");
            GUILayout.Label("0 / Esc  Overview     1  Team A     2  Team B");
            GUILayout.Label("Tab / Arrow keys  Cycle combatants");
            GUILayout.EndArea();
            DrawCapture();
        }

        private void DrawCapture()
        {
            const float width = 230f;
            float top = Screen.width >= 580 ? 14f : 160f;
            var capture = arena.DemoCapture;
            if (capture == null) return;
            int activeTeam = capture.CapturingTeam;
            int owner = capture.OwnerTeam;
            bool captured = activeTeam == 0 && owner != 0;

            GUILayout.BeginArea(new Rect(Screen.width - width - 14f, top, width, 153f), GUI.skin.box);
            GUILayout.Label("Capture point");
            Color previousContent = GUI.contentColor;
            GUILayout.BeginHorizontal();
            GUI.contentColor = teamAColor;
            GUILayout.Label($"A  {capture.PointsA}/{TeamCaptureControl.WinningScore}");
            GUI.contentColor = teamBColor;
            GUILayout.Label($"B  {capture.PointsB}/{TeamCaptureControl.WinningScore}");
            GUILayout.EndHorizontal();
            GUI.contentColor = TeamColor(owner);
            GUILayout.Label(owner == 0 ? "Owner: Neutral" : $"Owner: Team {(owner == 1 ? "A" : "B")}");
            GUI.contentColor = TeamColor(capture.Contested ? 0 : activeTeam);
            string attempt = activeTeam == 0 ? "" : $"Team {(activeTeam == 1 ? "A" : "B")}";
            if (capture.Contested) GUILayout.Label(activeTeam == 0 ? "Contested" : $"Contested · {attempt} paused");
            else if (activeTeam != 0) GUILayout.Label($"{attempt} capturing");
            else if (!captured) GUILayout.Label("Waiting for a team");
            GUI.contentColor = previousContent;
            GUILayout.Label(captured ? "Capture complete" : $"{capture.SecondsRemaining:0.0} s to capture");

            float progress = captured ? 1f : (float)(1d - capture.SecondsRemaining / TeamCaptureControl.HoldSeconds);
            Rect meter = GUILayoutUtility.GetRect(0f, 8f, GUILayout.ExpandWidth(true));
            Color previousColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            GUI.DrawTexture(meter, Texture2D.whiteTexture);
            meter.width *= progress;
            GUI.color = TeamColor(captured ? owner : activeTeam);
            GUI.DrawTexture(meter, Texture2D.whiteTexture);
            GUI.color = previousColor;
            GUILayout.EndArea();
        }

        private Color TeamColor(int team) => team == 1 ? teamAColor : team == 2 ? teamBColor : Color.white;

        private int Alive(int teamId) => combatants.Count(c => c.Actor.Alive && c.Actor.TeamId == teamId);

        private void OnDestroy()
        {
            if (previousTimeScale.HasValue) Time.timeScale = previousTimeScale.Value;
        }
    }
}
