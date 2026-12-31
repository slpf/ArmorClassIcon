using System.Collections.Generic;
using System.Linq;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using EFT.Utilities;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace ArmorClassIcon;

public static class IconUpdater
{
    private enum BadgeLayout
    {
        Inventory,
        Trader,
        Flea
    }

    private const float BadgeGap = 1.5f;
    private const float BadgePadding = 3f;
    private const string BadgeObjectName = "ArmorClassBadge";
    private const string DynamicBadgeObjectName = "ArmorClassDynamicBadge";
    private const float TraderBadgeScale = 0.9f;
    private const float FleaBadgeScale = 0.75f;
    private const float BadgeTopReserveRatio = 1.5f;
    private const long CacheCleanupInterval = 30_000;
    private const long HierarchyRecheckInterval = 10_000;

    private sealed class BadgePool(Transform parent)
    {
        public readonly Transform Parent = parent;
        public readonly List<Image> Badges = new();
        public int ChildCount = -1;
        public long NextHierarchyCheck;
    }

    private sealed class CloneOwners(GridItemView view)
    {
        public readonly GridItemView View = view;
        public readonly List<Transform> Parents = new();
        public int ChildCount = -1;
        public long NextHierarchyCheck;
    }

    private static readonly Dictionary<int, BadgePool> CloneCache = new();
    private static readonly Dictionary<int, BadgePool> BadgeCache = new();
    private static readonly Dictionary<int, CloneOwners> CloneOwnerCache = new();
    private static long _nextCacheCleanup;

    private static readonly Dictionary<int, (Canvas Canvas,
        Dictionary<(EItemViewType? Context, System.Type ViewClass), float> Heights)> ReferenceIconHeights = new();

    public static void Apply(GridItemView view, ItemViewStats stats, Item item, bool examined)
    {
        CleanupCachesIfNeeded();

        Image icon = stats != null ? stats._armorClassIcon : null;
        var cloneParent = icon != null ? icon.transform.parent : null;
        var clones = GetAndHidePool(CloneCache, cloneParent, BadgeObjectName);
        var badges = GetAndHidePool(BadgeCache, view != null ? view.transform : null, DynamicBadgeObjectName);

        if (view != null)
        {
            if (cloneParent != null)
                RememberCloneParent(view, cloneParent);
            else
                HideRemainingClones(view);
        }

        if (item is ArmorPlate && icon != null) return;

        if (icon != null) icon.gameObject.SetActive(false);

        if (view != null && !view.IsSearched) return;

        if (!IsKnownType(item)) return;

        if (!IsScreenEnabled(view)) return;

        if (!IsEnabled(item)) return;

        IconDisplayMode mode = ResolveDisplayMode(view);
        List<int> classes = CollectClasses(item, mode);

        if (classes.Count == 0) return;

        if (icon != null)
        {
            ShowBadges(view, icon, clones, classes, mode, examined);
            return;
        }

        if (view == null) return;

        ShowDynamicBadges(view, badges, classes, examined);
    }

    private static List<int> CollectClasses(Item item, IconDisplayMode mode)
    {
        if ((mode == IconDisplayMode.AllPlates || mode == IconDisplayMode.Custom)
            && item.TryGetItemComponent<ArmorHolderComponent>(out var holder)
            && holder.Item is CompoundItem compound)
        {
            var plates = CollectPlateClasses(compound, mode == IconDisplayMode.Custom, out var hasPlates);
            if (plates.Count > 0) return plates;
            if (hasPlates) return plates;
        }

        var classes = new List<int>();

        var own = item.GetItemComponent<ArmorComponent>();
        if (own != null && own.ArmorClass > 0) classes.Add(own.ArmorClass);

        foreach (var child in item.GetItemComponentsInChildren<CompositeArmorComponent>())
            if (child.ArmorClass > 0)
                classes.Add(child.ArmorClass);

        if (classes.Count == 0) return classes;

        var max = classes.Max();
        var min = classes.Min();

        if (mode == IconDisplayMode.MinMax && min != max) return new List<int> { max, min };

        return new List<int> { max };
    }

    private static List<int> CollectPlateClasses(CompoundItem item, bool filterByToggles, out bool hasPlates)
    {
        var plates = new List<int>();
        hasPlates = false;

        foreach (var slot in item.Slots.OfType<ArmorSlot>())
        foreach (var plate in slot.Items.OfType<ArmorPlate>())
        {
            if (plate.Armor.ArmorClass <= 0) continue;

            hasPlates = true;

            if (filterByToggles && !Settings.IsSlotShown(slot.ID)) continue;

            plates.Add(plate.Armor.ArmorClass);
        }

        return plates;
    }

    private static IconDisplayMode ResolveDisplayMode(GridItemView view)
    {
        return IsFleaView(view) ? Settings.FleaMode : Settings.InvMode;
    }

    private static bool IsFleaView(GridItemView view)
    {
        var viewType = view?.ItemContext?.ViewType;
        return viewType == EItemViewType.Ragfair || viewType == EItemViewType.NewOffer;
    }

    private static bool IsScreenEnabled(GridItemView view)
    {
        var viewType = view?.ItemContext?.ViewType;

        switch (viewType)
        {
            case EItemViewType.Ragfair:
            case EItemViewType.NewOffer:
                return Settings.ShowOnFlea.Value;

            case EItemViewType.TradingTrader:
            case EItemViewType.TradingSell:
            case EItemViewType.TradingPlayer:
                return Settings.ShowAtTraders.Value;

            default:
                return Settings.ShowInInventory.Value;
        }
    }

    private static void ShowBadges(GridItemView view, Image icon, BadgePool pool,
        List<int> classes, IconDisplayMode mode, bool examined)
    {
        var baseSize = icon.rectTransform.sizeDelta;
        if (baseSize.x <= 0f || baseSize.y <= 0f)
            baseSize = icon.rectTransform.rect.size;

        StoreReferenceIconHeight(view, icon, baseSize);

        var vertical = mode == IconDisplayMode.MinMax;

        ShowBadge(icon, icon, classes[0], 0, examined, vertical, baseSize);

        if (pool == null) return;

        var clones = pool.Badges;
        for (var i = 1; i < classes.Count; i++)
        {
            while (clones.Count < i)
                AddToPool(pool, CreateClone(icon));

            ShowBadge(icon, clones[i - 1], classes[i], i, examined, vertical, baseSize);
        }
    }

    private static void ShowBadge(Image original, Image badge, int armorClass, int index, bool examined, bool vertical,
        Vector2 size)
    {
        var sprite = ResourcesCache.Pop<Sprite>("Mod Types/icon_type_mod_armor_plate_" + armorClass);
        if (sprite == null) return;

        var offset = vertical
            ? new Vector2(0f, index * (size.y + BadgeGap))
            : new Vector2(index * (size.x + BadgeGap), 0f);

        badge.sprite = sprite;
        badge.rectTransform.anchoredPosition = original.rectTransform.anchoredPosition + offset;
        badge.gameObject.SetActive(examined);
    }

    private static Image CreateClone(Image original)
    {
        Image clone = Object.Instantiate(original, original.transform.parent);
        clone.gameObject.name = BadgeObjectName;
        clone.gameObject.SetActive(false);
        return clone;
    }

    private static BadgePool GetAndHidePool(Dictionary<int, BadgePool> cache, Transform parent, string objectName)
    {
        if (parent == null) return null;

        var id = parent.GetInstanceID();
        if (!cache.TryGetValue(id, out var pool) || pool.Parent != parent)
        {
            pool = new BadgePool(parent);
            cache[id] = pool;
        }

        var childCount = parent.childCount;
        var now = System.Environment.TickCount64;
        var rebuild = pool.ChildCount != childCount || now >= pool.NextHierarchyCheck;

        if (!rebuild)
        {
            foreach (var badge in pool.Badges)
            {
                if (badge == null || badge.transform.parent != parent)
                {
                    rebuild = true;
                    break;
                }
            }
        }

        if (rebuild)
        {
            pool.Badges.Clear();
            for (var i = 0; i < childCount; i++)
            {
                var child = parent.GetChild(i);
                if (child == null || child.gameObject.name != objectName) continue;

                var badge = child.GetComponent<Image>();
                if (badge != null) pool.Badges.Add(badge);
            }

            pool.ChildCount = childCount;
            pool.NextHierarchyCheck = now + HierarchyRecheckInterval;
        }

        foreach (var badge in pool.Badges)
            badge.gameObject.SetActive(false);

        return pool;
    }

    private static void AddToPool(BadgePool pool, Image badge)
    {
        pool.Badges.Add(badge);
        pool.ChildCount = pool.Parent.childCount;
    }

    private static CloneOwners GetCloneOwners(GridItemView view)
    {
        var id = view.GetInstanceID();
        if (!CloneOwnerCache.TryGetValue(id, out var owners) || owners.View != view)
        {
            owners = new CloneOwners(view);
            CloneOwnerCache[id] = owners;
        }

        return owners;
    }

    private static void RememberCloneParent(GridItemView view, Transform parent)
    {
        var owners = GetCloneOwners(view);
        bool found = false;

        for (var i = owners.Parents.Count - 1; i >= 0; i--)
        {
            var previous = owners.Parents[i];
            if (previous == parent)
            {
                found = true;
                continue;
            }

            if (previous == null || previous.GetComponentInParent<GridItemView>(true) != view)
            {
                owners.Parents.RemoveAt(i);
                owners.ChildCount = -1;
                continue;
            }

            GetAndHidePool(CloneCache, previous, BadgeObjectName);
        }

        if (!found)
        {
            owners.Parents.Add(parent);
            owners.ChildCount = -1;
        }
    }

    private static void HideRemainingClones(GridItemView view)
    {
        var owners = GetCloneOwners(view);
        var root = view.transform;
        var childCount = root.childCount;
        var now = System.Environment.TickCount64;
        var rebuild = owners.ChildCount != childCount || now >= owners.NextHierarchyCheck;

        for (var i = owners.Parents.Count - 1; i >= 0; i--)
        {
            var parent = owners.Parents[i];
            if (parent != null && parent.IsChildOf(root)) continue;
            owners.Parents.RemoveAt(i);
            rebuild = true;
        }

        if (rebuild)
        {
            owners.Parents.Clear();
            foreach (var badge in view.GetComponentsInChildren<Image>(true))
            {
                if (badge == null || badge.gameObject.name != BadgeObjectName) continue;
                if (badge.GetComponentInParent<GridItemView>(true) != view) continue;

                var parent = badge.transform.parent;
                if (parent != null && !owners.Parents.Exists(existing => existing == parent))
                    owners.Parents.Add(parent);
            }

            owners.ChildCount = childCount;
            owners.NextHierarchyCheck = now + HierarchyRecheckInterval;
        }

        foreach (var parent in owners.Parents)
            GetAndHidePool(CloneCache, parent, BadgeObjectName);
    }

    private static void CleanupCachesIfNeeded()
    {
        var now = System.Environment.TickCount64;
        if (now < _nextCacheCleanup) return;
        _nextCacheCleanup = now + CacheCleanupInterval;

        RemoveDeadEntries(CloneCache, entry => entry.Parent == null);
        RemoveDeadEntries(BadgeCache, entry => entry.Parent == null);
        RemoveDeadEntries(CloneOwnerCache, entry => entry.View == null);
        RemoveDeadEntries(ReferenceIconHeights, entry => entry.Canvas == null);
    }

    private static void RemoveDeadEntries<T>(Dictionary<int, T> cache, System.Func<T, bool> isDead)
    {
        foreach (var entry in cache)
            if (isDead(entry.Value)) cache.Remove(entry.Key);
    }

    private static void ShowDynamicBadges(GridItemView view, BadgePool pool, List<int> classes, bool examined)
    {
        if (pool == null) return;
        var badges = pool.Badges;
        var flea = IsFleaView(view);

        var sprites = new Sprite[classes.Count];
        var sizes = new Vector2[classes.Count];

        for (var i = 0; i < classes.Count; i++)
        {
            sprites[i] = ResourcesCache.Pop<Sprite>("Mod Types/icon_type_mod_armor_plate_" + classes[i]);

            if (sprites[i] == null) continue;

            sizes[i] = flea
                ? sprites[i].rect.size * FleaBadgeScale
                : GetLocalBadgeSize(view, sprites[i]);
        }

        if (!flea) FitBadgesToView(view, sizes);

        for (var i = 0; i < classes.Count; i++)
        {
            if (sprites[i] == null) continue;

            while (badges.Count <= i) AddToPool(pool, CreateBadge(view));

            var size = sizes[i];

            var badge = badges[i];
            badge.sprite = sprites[i];
            badge.rectTransform.sizeDelta = size;
            badge.rectTransform.anchoredPosition = new Vector2(
                BadgePadding,
                BadgePadding + (classes.Count - 1 - i) * (size.y + BadgeGap));
            badge.gameObject.SetActive(examined);
        }
    }

    private static Vector2 GetLocalBadgeSize(GridItemView view, Sprite sprite)
    {
        float viewScale = Mathf.Abs(view.transform.lossyScale.y);
        Canvas canvas = GetRootCanvas(view);

        if (canvas != null && viewScale > 0.0001f && sprite.rect.height > 0f
            && ReferenceIconHeights.TryGetValue(canvas.GetInstanceID(), out var cached)
            && cached.Canvas == canvas)
        {
            var heights = cached.Heights;
            BadgeLayout layout = ResolveBadgeLayout(view);
            EItemViewType? context = view.ItemContext?.ViewType;
            bool exactMatch = heights.TryGetValue((context, view.GetType()), out float worldHeight);
            bool contextMatch = !exactMatch && TryGetContextHeight(heights, context, out worldHeight);
            bool inventoryFallback = false;

            if (!exactMatch && !contextMatch)
            {
                EItemViewType fallbackContext = layout == BadgeLayout.Trader
                    ? EItemViewType.TradingPlayer
                    : EItemViewType.Inventory;

                if (!TryGetContextHeight(heights, fallbackContext, out worldHeight)
                    && fallbackContext != EItemViewType.Inventory)
                    inventoryFallback = TryGetContextHeight(heights, EItemViewType.Inventory, out worldHeight);
            }

            if (worldHeight > 0f)
            {
                float layoutScale = inventoryFallback ? TraderBadgeScale : 1f;
                float targetHeight = worldHeight / viewScale * layoutScale;
                return sprite.rect.size * (targetHeight / sprite.rect.height);
            }
        }

        return sprite.rect.size * (ResolveBadgeLayout(view) == BadgeLayout.Trader ? TraderBadgeScale : 1f);
    }

    private static bool TryGetContextHeight(
        Dictionary<(EItemViewType? Context, System.Type ViewClass), float> heights,
        EItemViewType? context,
        out float height)
    {
        float total = 0f;
        int count = 0;

        foreach (KeyValuePair<(EItemViewType? Context, System.Type ViewClass), float> entry in heights)
        {
            if (entry.Key.Context != context) continue;

            total += entry.Value;
            count++;
        }

        height = count > 0 ? total / count : 0f;
        return count > 0;
    }

    private static void StoreReferenceIconHeight(GridItemView view, Image icon, Vector2 baseSize)
    {
        if (view == null) return;

        Canvas canvas = GetRootCanvas(icon);
        float worldHeight = baseSize.y * Mathf.Abs(icon.transform.lossyScale.y);

        if (canvas == null || worldHeight <= 0.0001f || float.IsNaN(worldHeight) || float.IsInfinity(worldHeight)) return;

        var id = canvas.GetInstanceID();
        if (!ReferenceIconHeights.TryGetValue(id, out var cached) || cached.Canvas != canvas)
        {
            cached = (canvas, new Dictionary<(EItemViewType? Context, System.Type ViewClass), float>());
            ReferenceIconHeights[id] = cached;
        }

        cached.Heights[(view.ItemContext?.ViewType, view.GetType())] = worldHeight;
    }

    private static Canvas GetRootCanvas(Component component)
    {
        Canvas canvas = component != null ? component.GetComponentInParent<Canvas>() : null;
        return canvas != null ? canvas.rootCanvas : null;
    }

    private static BadgeLayout ResolveBadgeLayout(GridItemView view)
    {
        EItemViewType? viewType = view?.ItemContext?.ViewType;

        return viewType switch
        {
            EItemViewType.Ragfair or EItemViewType.NewOffer => BadgeLayout.Flea,
            EItemViewType.TradingTrader or EItemViewType.TradingSell or EItemViewType.TradingPlayer =>
                BadgeLayout.Trader,
            _ => BadgeLayout.Inventory
        };
    }

    private static void FitBadgesToView(GridItemView view, Vector2[] sizes)
    {
        var rect = view.RectTransform.rect;
        if (rect.height <= 0f || rect.width <= 0f) return;

        var count = 0;
        var height = 0f;
        var width = 0f;

        foreach (var size in sizes)
        {
            if (size == Vector2.zero) continue;

            count++;
            height = size.y;
            width = Mathf.Max(width, size.x);
        }

        if (count == 0 || height <= 0f || width <= 0f) return;

        var neededHeight = count * height + (count - 1) * BadgeGap + 2f * BadgePadding + height * BadgeTopReserveRatio;
        var fitHeight = Mathf.Min(1f, (rect.height - 2f * BadgePadding) / neededHeight);
        var fitWidth = Mathf.Min(1f, (rect.width - 2f * BadgePadding) / width);
        var fit = Mathf.Max(Mathf.Min(fitHeight, fitWidth), 0.05f);

        if (fit >= 1f) return;

        for (var i = 0; i < sizes.Length; i++) sizes[i] *= fit;
    }

    private static Image CreateBadge(GridItemView view)
    {
        Image badge = new GameObject(DynamicBadgeObjectName, Il2CppType.Of<Image>()).GetComponent<Image>();
        badge.raycastTarget = false;
        badge.preserveAspect = true;
        badge.transform.SetParent(view.transform, false);

        var rect = badge.rectTransform;
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 0f);
        rect.pivot = new Vector2(0f, 0f);

        badge.gameObject.SetActive(false);
        return badge;
    }

    private static bool IsKnownType(Item item)
    {
        return item is Armor or Headwear or Vest or Visors or FaceCover or ArmoredEquipment or ArmorPlate;
    }

    private static bool IsEnabled(Item item)
    {
        return item switch
        {
            Armor => Settings.EnableBodyArmor.Value,
            Headwear => Settings.EnableHeadwear.Value,
            Vest => Settings.EnableArmoredRigs.Value,
            Visors => Settings.EnableVisors.Value,
            FaceCover => Settings.EnableFaceCovers.Value,
            ArmorPlate => Settings.EnableBodyArmor.Value,
            ArmoredEquipment => Settings.EnableAccessories.Value,
            _ => false
        };
    }
}
