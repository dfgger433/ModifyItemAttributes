using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace ModifyItemAttributes;

/// <summary>原生教程选课页中的可搜索物品课程，不修改原版课程进度。</summary>
public sealed class ItemGuideCourse : TutorialCourse
{
    private string query = "", selected;
    private Vector2 listScroll, detailScroll;
    private Font font;
    private GUIStyle bodyText, heading, choice, input;
    internal static bool Active => TutorialHandler.main && TutorialHandler.main.activeCourse is ItemGuideCourse;
    internal static Func<Recipe, bool> IsDeleted;

    /// <summary>提供原生课程标题键。</summary>
    /// <returns>供游戏本地化系统查找的键。</returns>
    public override string LocaleName() => ItemLessons.CourseKey;

    /// <summary>保持课程可查看，直至玩家返回选课页。</summary>
    /// <returns>游戏教程处理器管理的课程协程。</returns>
    public override IEnumerator Sequence()
    {
        while (Active) yield return null;
    }

    private void OnGUI()
    {
        if (!Active || TutorialHandler.main.activeCourse != this || Item.GlobalItems == null) return;
        if (bodyText == null)
        {
            font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 17);
            bodyText = new GUIStyle(GUI.skin.label) { font = font, fontSize = 17, wordWrap = true, richText = false };
            heading = new GUIStyle(bodyText) { fontSize = 22, fontStyle = FontStyle.Bold, wordWrap = false };
            choice = new GUIStyle(GUI.skin.button) { font = font, fontSize = 16, wordWrap = false, richText = false };
            input = new GUIStyle(GUI.skin.textField) { font = font, fontSize = 17, alignment = TextAnchor.MiddleLeft };
        }
        var original = GUI.matrix;
        var depth = GUI.depth;
        try
        {
            GUI.depth = -8900;
            float scale = Mathf.Min(Screen.width / 1000f, Screen.height / 650f, 1.5f);
            GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - 960 * scale) / 2, (Screen.height - 610 * scale) / 2, 0),
                Quaternion.identity, new Vector3(scale, scale, 1));
            var old = GUI.color;
            GUI.color = new Color32(26, 36, 47, 255);
            GUI.DrawTexture(new Rect(0, 0, 960, 610), Texture2D.whiteTexture);
            GUI.color = old;
            GUI.Label(new Rect(22, 15, 420, 40), "物品教程   /   " + ItemLessons.Ids.Length, heading);
            if (GUI.Button(new Rect(773, 14, 165, 35), "返回课程列表", choice) ||
                (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape))
            {
                if (Event.current.type == EventType.KeyDown) Event.current.Use();
                var handler = TutorialHandler.main;
                handler.EndCourse();
                handler.courseText.text = "";
                handler.courseSelectScreen.SetActive(true);
                return;
            }
            GUI.Label(new Rect(22, 65, 310, 29), "搜索物品名或 ID", bodyText);
            string next = GUI.TextField(new Rect(22, 98, 314, 34), query, 100, input);
            if (next != query) { query = next; listScroll = Vector2.zero; }
            var matches = ItemLessons.Ids.Where(id => Item.GlobalItems.TryGetValue(id, out var item) && item != null &&
                (id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 || (item.fullName ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            if (matches.Length == 0) { GUI.Label(new Rect(22, 156, 310, 65), "没有匹配物品。", bodyText); return; }
            if (!matches.Contains(selected)) { selected = matches[0]; detailScroll = Vector2.zero; }
            listScroll = GUI.BeginScrollView(new Rect(22, 144, 318, 444), listScroll, new Rect(0, 0, 295, matches.Length * 41));
            int first = Math.Max(0, (int)(listScroll.y / 41));
            for (int i = first; i < Math.Min(first + 12, matches.Length); i++)
            {
                string id = matches[i];
                GUI.color = selected == id ? new Color32(145, 209, 255, 255) : old;
                if (GUI.Button(new Rect(0, i * 41, 292, 38), Item.GlobalItems[id].fullName ?? id, choice))
                { selected = id; detailScroll = Vector2.zero; }
            }
            GUI.color = old;
            GUI.EndScrollView();
            var info = Item.GlobalItems[selected];
            GUI.Label(new Rect(363, 65, 570, 34), info.fullName ?? selected, heading);
            GUI.Label(new Rect(363, 101, 570, 32), selected, bodyText);
            string details = ItemLessons.Details(selected, info, Recipes.recipes.Where(r => IsDeleted?.Invoke(r) != true));
            float height = bodyText.CalcHeight(new GUIContent(details), 545) + 10;
            detailScroll = GUI.BeginScrollView(new Rect(363, 144, 575, 444), detailScroll, new Rect(0, 0, 548, height));
            GUI.Label(new Rect(0, 0, 545, height), details, bodyText);
            GUI.EndScrollView();
        }
        finally { GUI.matrix = original; GUI.depth = depth; }
    }

    private void OnDestroy() { if (font) Destroy(font); }
}
