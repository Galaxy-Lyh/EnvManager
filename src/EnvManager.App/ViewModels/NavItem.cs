using System;
using System.Windows.Controls;

namespace EnvManager.App.ViewModels;

/// <summary>导航列表条目基类(普通项或分组标题)。</summary>
public abstract class NavEntry
{
    public required string Title { get; init; }
    public abstract bool IsHeader { get; }
}

/// <summary>分组标题(不可选中)。</summary>
public sealed class NavHeader : NavEntry
{
    public override bool IsHeader => true;
}

/// <summary>导航项:键、图标字形与页面工厂。</summary>
public sealed class NavItem : NavEntry
{
    public required string Key { get; init; }
    public required string Glyph { get; init; }
    public required Func<UserControl> CreatePage { get; init; }
    public override bool IsHeader => false;
}
