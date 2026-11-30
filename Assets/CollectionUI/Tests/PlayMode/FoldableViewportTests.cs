#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.TestTools;
using CollectionUI.Samples;

namespace CollectionUI.Tests
{
    public class FoldableViewportTests
    {
        [UnityTest]
        public IEnumerator ScrollWhileFoldingLeftToRight() => Run(false);
        [UnityTest]
        public IEnumerator ScrollWhileFoldingRightToLeft() => Run(true);
        [UnityTest]
        public IEnumerator InsertWhileScrollingLeftToRight() => Run(false, true);
        [UnityTest]
        public IEnumerator InsertWhileScrollingRightToLeft() => Run(true, true);

        [UnityTest]
        public IEnumerator DeleteWhileScrollingLeftToRight() => Run(false, delete: true);
        [UnityTest]
        public IEnumerator DeleteWhileScrollingRightToLeft() => Run(true, delete: true);

        IEnumerator Run(bool rtl, bool insert = false, bool delete = false)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("逐帧检查实际画面需要图形设备。");
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(DemoAssetPaths.Asset("CollectionViewDemo.prefab")));
            var go = new GameObject("Camera", typeof(Camera));
            var cam = go.GetComponent<Camera>();
            cam.orthographic = true;
            cam.transform.position = new Vector3(0, 0, -10);
            var rt = new RenderTexture(1080, 1920, 24);
            rt.Create();
            cam.targetTexture = rt;
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.planeDistance = 1;
            root.GetComponent<CanvasScaler>().enabled = false;
            canvas.scaleFactor = 1;
            var safe = root.GetComponentInChildren<DemoSafeArea>();
            safe.enabled = false;
            var sr = (RectTransform)safe.transform;
            sr.anchorMin = Vector2.zero;
            sr.anchorMax = Vector2.one;
            sr.offsetMin = sr.offsetMax = Vector2.zero;
            var pixels = new Texture2D(1080, 1920, TextureFormat.RGB24, false);
            int renders = 0;
            Camera.CameraCallback cb = c =>
            {
                if (c == cam)
                    renders++;
            };
            Camera.onPostRender += cb;
            try
            {
                yield return null;
                yield return null;
                var demo = root.GetComponent<CollectionViewDemo>();
                demo.SetScenario(DemoScenario.Tags);
                demo.Load(1000);
                demo.SetDirection(rtl ? LayoutDirection.RightToLeft : LayoutDirection.LeftToRight);
                var v = demo.Collection;
                var scroll = v.ScrollRect;
                var vp = scroll.viewport;
                demo.enabled = false;
                v.ScrollToItem(delete ? "item-470" : "item-400");
                scroll.StopMovement();
                yield return null;
                if (insert || delete)
                {
                    var settingsForChange = v.GetSnapshotCopy().Sections.Select(section => section.Layout).ToArray();
                    foreach (bool removeAnchor in delete ? new[] { false, true } : new[] { false })
                    {
                        foreach (int count in new[] { 1, 20, 50 })
                        {
                            if (delete)
                            {
                                demo.Load(1000);
                                v.ScrollToItem("item-500");
                                scroll.StopMovement();
                                yield return null;
                            }
                            scroll.velocity = new Vector2(0, 600);
                            yield return null;
                            float offset = scroll.content.anchoredPosition.y;
                            var visible = new System.Collections.Generic.List<int>();
                            v.Layout.Query(new Rect(0, offset, v.Layout.ContentWidth, vp.rect.height), visible);
                            var anchor = visible.Select(i => v.Layout.Entries[i]).OrderBy(e => Mathf.Abs(e.Rect.y - offset)).First();
                            float relative = anchor.Rect.y - offset;
                            Vector2 velocity = scroll.velocity;
                            Assert.Greater(velocity.y, 0);
                            var expectedKey = anchor.Key;
                            var changes = new CollectionChangeSet();
                            if (delete)
                            {
                                Assert.AreEqual(ElementKind.Item, anchor.Kind);
                                int anchorIndex = visible.First(i => v.Layout.Entries[i].Key == anchor.Key);
                                int first = removeAnchor ? anchorIndex - count / 2 : anchorIndex - count;
                                if (removeAnchor)
                                    expectedKey = v.Layout.Entries[first + count].Key;
                                for (int i = first; i < first + count; i++)
                                    changes.RemoveItem(v.Layout.Entries[i].Item.Id);
                            }
                            else
                            {
                                Assert.IsTrue(v.Layout.TryGetItem("item-400", out var target));
                                for (int i = 0; i < count; i++)
                                {
                                    var item = target.Item.Copy();
                                    item.Id = "insert-" + count + "-" + i;
                                    changes.InsertItem(target.SectionId, target.ItemIndex + i, item);
                                }
                            }

                            int before = renders;
                            v.ApplyChanges(changes);
                            Assert.IsTrue(v.Layout.TryGetKey(expectedKey, out var next));
                            Assert.AreEqual(relative, next.Rect.y - scroll.content.anchoredPosition.y, .03f);
                            Assert.AreEqual(velocity, scroll.velocity);
                            yield return null;
                            Assert.Greater(renders, before);
                            CheckVisiblePixels(scroll, vp, v, cam, rt, pixels, count);
                            CheckRows(v, v.Layout.ContentWidth, rtl, settingsForChange);
                        }
                    }
                    yield break;
                }

                // 两次展开和收起，反向滚动时也应保留本帧滚动后的锚点。
                float maxDrift = 0;
                var settings = v.GetSnapshotCopy().Sections.Select(section => section.Layout).ToArray();
                for (int frame = 0; frame <= 128; frame++)
                {
                    int phase = frame % 64;
                    float w = 420 + (phase <= 32 ? phase : 64 - phase) * 18;
                    float off = scroll.content.anchoredPosition.y + (frame < 64 ? 12 : -12);
                    scroll.content.anchoredPosition = new Vector2(0, off);
                    var anchor = v.Layout.Entries.Where(e => e.Rect.Overlaps(new Rect(0, off, v.Layout.ContentWidth, vp.rect.height))).OrderBy(e => Mathf.Abs(e.Rect.y - off)).First();
                    float relative = anchor.Rect.y - off;
                    vp.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
                    int before = renders;
                    yield return null;
                    Assert.AreEqual(w, v.Layout.ContentWidth);
                    Assert.IsTrue(v.Layout.TryGetKey(anchor.Key, out var now));
                    maxDrift = Mathf.Max(maxDrift, Mathf.Abs(now.Rect.y - scroll.content.anchoredPosition.y - relative));
                    Assert.Less(maxDrift, .03f, "anchor frame " + frame);
                    CheckRows(v, w, rtl, settings);
                    Assert.Greater(renders, before, "必须读取本帧自然渲染的画面");
                    CheckVisiblePixels(scroll, vp, v, cam, rt, pixels, frame);
                }
            }
            finally
            {
                Camera.onPostRender -= cb;
                cam.targetTexture = null;
                Object.Destroy(root);
                Object.Destroy(go);
                Object.Destroy(rt);
                Object.Destroy(pixels);
            }
        }

        // 按业务测量值和分区间距独立计算换行，检查每个标签的物理坐标。
        static void CheckRows(CollectionView v, float w, bool rtl, SectionLayoutSettings[] settings)
        {
            float right = 0, row = 0, height = 0;
            int sec = -1;
            foreach (var e in v.Layout.Entries)
            {
                if (e.Kind != ElementKind.Item)
                    continue;
                var style = settings[e.SectionIndex];
                float available = w - style.Insets.Left - style.Insets.Right;
                var size = DemoContent.Measure(e.Item, available);
                float x = right + style.HorizontalSpacing;
                if (e.SectionIndex != sec)
                {
                    sec = e.SectionIndex;
                    row = e.Rect.y;
                    x = 0;
                    height = 0;
                }
                else if (x + size.x > available)
                {
                    row += height + style.VerticalSpacing;
                    x = 0;
                    height = 0;
                }

                Assert.AreEqual(row, e.Rect.y);
                Assert.AreEqual(rtl ? w - style.Insets.Right - x - size.x : style.Insets.Left + x, e.Rect.x);
                Assert.AreEqual(size, e.Rect.size);
                right = x + size.x;
                height = Mathf.Max(height, size.y);
            }
        }

        // 部分可见标签检查绑定和位置；完整可见标签还需在实际画面中同时找到白字和蓝色底板。
        static void CheckVisiblePixels(ScrollRect scroll, RectTransform vp, CollectionView v, Camera cam, RenderTexture rt, Texture2D pixels, int frame)
        {
            var cells = scroll.content.GetComponentsInChildren<TagCell>().ToDictionary(c => c.ItemId);
            var corners = new Vector3[4];
            vp.GetWorldCorners(corners);
            var ul = cam.WorldToScreenPoint(corners[1]);
            var previousTarget = RenderTexture.active;
            try
            {
                RenderTexture.active = rt;
                pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            }
            finally
            {
                RenderTexture.active = previousTarget;
            }

            var bytes = pixels.GetRawTextureData<byte>();
            int tags = 0;
            foreach (var e in v.Layout.Entries)
            {
                if (e.Kind != ElementKind.Item)
                    continue;
                var box = e.Rect;
                float sy = box.y - scroll.content.anchoredPosition.y;
                if (sy + box.height <= 0 || sy >= vp.rect.height)
                    continue;
                Assert.IsTrue(cells.TryGetValue(e.Item.Id, out var cell));
                Assert.IsTrue(cell.IsBound);
                var c = (RectTransform)cell.transform;
                Assert.AreEqual(new Vector2(box.x, -box.y), c.anchoredPosition);
                if (sy < 0 || sy + box.height > vp.rect.height)
                    continue;
                int bright = 0, dark = 0;
                for (int y = (int)(ul.y - sy - box.height) + 2; y < (int)(ul.y - sy) - 2; y += 2)
                    for (int xx = (int)(ul.x + box.x) + 2; xx < (int)(ul.x + box.xMax) - 2; xx += 2)
                    {
                        int k = 3 * (1080 * y + xx);
                        int r = bytes[k], g = bytes[k + 1], b = bytes[k + 2];
                        if (r > 180 && g > 180 && b > 180)
                            bright++;
                        if (b > r + 12 && g > r + 8)
                            dark++;
                    }

                Assert.Greater(bright, 0, "glyphs frame " + frame + " " + e.Item.Id);
                Assert.Greater(dark, 0, "background");
                tags++;
            }

            Assert.Greater(tags, 0);
        }
    }
}
#endif
