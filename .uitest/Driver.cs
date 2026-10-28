// PencilUiDriver: minimal UIA driver for testing the Pencil2 WPF app (C# 5 syntax).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Windows.Automation;

static class Program
{
    const string AppProcessName = "Pencil2.App";

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            if (args.Length == 0) { Usage(); return 2; }
            switch (args[0])
            {
                case "windows": return CmdWindows();
                case "tree": return CmdTree(args);
                case "find": return CmdFindPrint(args);
                case "click": return CmdClick(args);
                case "set": return CmdSet(args);
                case "shot": return CmdShot(args);
                case "grid": return CmdGrid(args);
                case "combo": return CmdCombo(args);
                case "pick": return CmdPick(args);
                case "sel": return CmdSel(args);
                default: Usage(); return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
    }

    static void Usage()
    {
        Console.WriteLine("commands: windows | tree <winTitle> [depth] | find <win> <crit> | click <win> <crit> | set <win> <crit> <text> | shot <win> <path> | grid <win> <crit> | combo <win> <crit> | pick <win> <crit> <text> | sel <win> <crit>");
    }

    static AutomationElement RootWindow(string titlePart)
    {
        System.Diagnostics.Process[] procs = System.Diagnostics.Process.GetProcessesByName(AppProcessName);
        if (procs.Length == 0) throw new Exception("Pencil2.App is not running");
        int pid = procs[0].Id;
        AutomationElement root = AutomationElement.RootElement;
        PropertyCondition cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
        AutomationElementCollection wins = root.FindAll(TreeScope.Children, cond);
        if (wins.Count == 0) throw new Exception("no top-level window for pid " + pid);
        foreach (AutomationElement w in wins)
        {
            if (string.IsNullOrEmpty(titlePart) || w.Current.Name.Contains(titlePart)) return w;
        }
        return wins[0];
    }

    static AutomationElement FindOne(AutomationElement parent, string crit, bool throwIfMissing = true)
    {
        List<AutomationElement> all = FindAll(parent, crit);
        if (all.Count == 0)
        {
            if (throwIfMissing) throw new Exception("element not found: " + crit);
            return null;
        }
        return all[0];
    }

    static bool Matches(AutomationElement e, string crit)
    {
        AutomationElement.AutomationElementInformation c = e.Current;
        string[] parts = crit.Split('+');
        foreach (string part in parts)
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) return false;
            string k = part.Substring(0, eq);
            string v = part.Substring(eq + 1);
            string actual;
            if (k == "id") actual = c.AutomationId;
            else if (k == "name") actual = c.Name;
            else if (k == "contains-name") actual = c.Name;
            else if (k == "type") actual = c.ControlType.ProgrammaticName.Replace("ControlType.", "");
            else if (k == "class") actual = c.ClassName;
            else return false;
            if (actual == null) actual = "";
            if (k == "contains-name") { if (!actual.Contains(v)) return false; }
            else if (v.EndsWith("*")) { if (!actual.StartsWith(v.TrimEnd('*'))) return false; }
            else if (actual != v) return false;
        }
        return true;
    }

    static List<AutomationElement> FindAll(AutomationElement parent, string crit)
    {
        AutomationElementCollection raw = parent.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        List<AutomationElement> list = new List<AutomationElement>();
        foreach (AutomationElement e in raw) if (Matches(e, crit)) list.Add(e);
        return list;
    }

    static int CmdWindows()
    {
        System.Diagnostics.Process[] procs = System.Diagnostics.Process.GetProcessesByName(AppProcessName);
        if (procs.Length == 0) { Console.WriteLine("not-running"); return 1; }
        AutomationElement root = AutomationElement.RootElement;
        PropertyCondition cond = new PropertyCondition(AutomationElement.ProcessIdProperty, procs[0].Id);
        AutomationElementCollection wins = root.FindAll(TreeScope.Children, cond);
        foreach (AutomationElement w in wins)
        {
            AutomationElement.AutomationElementInformation c = w.Current;
            Rect r = c.BoundingRectangle;
            Console.WriteLine(c.NativeWindowHandle + "\t" + c.Name + "\t" + r.X + "," + r.Y + " " + r.Width + "x" + r.Height);
        }
        return 0;
    }

    static int CmdTree(string[] args)
    {
        AutomationElement win = RootWindow(args.Length > 1 ? args[1] : "");
        int maxDepth = args.Length > 2 ? int.Parse(args[2]) : 25;
        StringBuilder sb = new StringBuilder();
        Walk(win, 0, maxDepth, sb);
        Console.WriteLine(sb.ToString());
        return 0;
    }

    static void Walk(AutomationElement el, int depth, int maxDepth, StringBuilder sb)
    {
        if (depth > maxDepth) return;
        AutomationElement.AutomationElementInformation c = el.Current;
        string val = "";
        ObjectPattern op;
        ValuePattern vp;
        RangeValuePattern rp;
        if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vp)) val = vp.Current.Value;
        if (string.IsNullOrEmpty(val) && el.TryGetCurrentPattern(RangeValuePattern.Pattern, out rp)) val = rp.Current.Value.ToString();
        sb.Append(new string(' ', depth * 2));
        sb.Append('[').Append(c.ControlType.ProgrammaticName.Replace("ControlType.", ""))
          .Append("] id='").Append(c.AutomationId).Append("' name='").Append(c.Name).Append('\'');
        if (!string.IsNullOrEmpty(val)) sb.Append(" val='").Append(val).Append('\'');
        sb.AppendLine();
        AutomationElementCollection kids = el.FindAll(TreeScope.Children, Condition.TrueCondition);
        foreach (AutomationElement k in kids) Walk(k, depth + 1, maxDepth, sb);
    }

    static int CmdFindPrint(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        AutomationElement el = FindOne(win, args[2], false);
        if (el == null) { Console.WriteLine("NOT-FOUND"); return 1; }
        AutomationElement.AutomationElementInformation c = el.Current;
        Rect r = c.BoundingRectangle;
        Console.WriteLine("FOUND [" + c.ControlType.ProgrammaticName + "] id='" + c.AutomationId + "' name='" + c.Name + "' enabled=" + c.IsEnabled + " rect=" + r.X + "," + r.Y + " " + r.Width + "x" + r.Height);
        return 0;
    }

    static int CmdClick(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        AutomationElement el = FindOne(win, args[2]);
        if (!el.Current.IsEnabled) throw new Exception("element is disabled: " + args[2]);
        InvokePattern ip; TogglePattern tp; SelectionItemPattern sp; ExpandCollapsePattern ep;
        if (el.TryGetCurrentPattern(InvokePattern.Pattern, out ip)) { ip.Invoke(); Console.WriteLine("invoked"); return 0; }
        if (el.TryGetCurrentPattern(TogglePattern.Pattern, out tp)) { tp.Toggle(); Console.WriteLine("toggled"); return 0; }
        if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp)) { sp.Select(); Console.WriteLine("selected"); return 0; }
        if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out ep))
        {
            if (ep.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) ep.Expand(); else ep.Collapse();
            Console.WriteLine("expandcollapsed"); return 0;
        }
        throw new Exception("no action pattern on: " + args[2]);
    }

    static int CmdSet(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        AutomationElement el = FindOne(win, args[2]);
        ValuePattern vp;
        if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out vp)) throw new Exception("no value pattern on: " + args[2]);
        vp.SetValue(args[3]);
        Console.WriteLine("set ok");
        return 0;
    }

    static int CmdShot(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        Rect r = win.Current.BoundingRectangle;
        if (r.Width <= 0) throw new Exception("window has no rect (minimized?)");
        int x = (int)Math.Floor(r.X), y = (int)Math.Floor(r.Y);
        int w = (int)Math.Ceiling(r.Width), h = (int)Math.Ceiling(r.Height);
        using (Bitmap bmp = new Bitmap(w, h))
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(x, y, 0, 0, bmp.Size);
            bmp.Save(args[2], ImageFormat.Png);
        }
        Console.WriteLine("saved " + args[2] + " " + w + "x" + h + " at " + x + "," + y);
        return 0;
    }

    static int CmdGrid(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        AutomationElement grid = FindOne(win, args[2]);
        AutomationElementCollection items = grid.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem));
        foreach (AutomationElement row in items)
        {
            AutomationElementCollection cells = row.FindAll(TreeScope.Children, Condition.TrueCondition);
            List<string> vals = new List<string>();
            foreach (AutomationElement c in cells)
            {
                string v = c.Current.Name;
                if (string.IsNullOrEmpty(v))
                {
                    ValuePattern p2;
                    if (c.TryGetCurrentPattern(ValuePattern.Pattern, out p2)) v = p2.Current.Value;
                }
                vals.Add(v);
            }
            Console.WriteLine(string.Join(" | ", vals));
        }
        Console.WriteLine("-- " + items.Count + " rows");
        return 0;
    }

    static int CmdCombo(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        AutomationElement combo = FindOne(win, args[2]);
        AutomationElementCollection items = combo.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        foreach (AutomationElement it in items) Console.WriteLine(it.Current.Name);
        Console.WriteLine("-- " + items.Count + " items; selection:");
        SelectionPattern sp;
        if (combo.TryGetCurrentPattern(SelectionPattern.Pattern, out sp))
        {
            AutomationElement[] sel = sp.Current.GetSelection();
            foreach (AutomationElement s in sel) Console.WriteLine("> " + s.Current.Name);
        }
        return 0;
    }

    static int CmdPick(string[] args)
    {
        AutomationElement win = RootWindow(args[1]);
        AutomationElement combo = FindOne(win, args[2]);
        ExpandCollapsePattern ep;
        if (combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out ep) && ep.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
            ep.Expand();
        AutomationElementCollection items = combo.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        foreach (AutomationElement it in items)
        {
            if (it.Current.Name == args[3])
            {
                SelectionItemPattern sp;
                if (it.TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp)) { sp.Select(); Console.WriteLine("picked " + args[3]); return 0; }
            }
        }
        throw new Exception("item not found in combo: " + args[3]);
    }

    static int CmdSel(string[] args)
    {
        // Select a row (DataItem) in a grid by criterion
        AutomationElement win = RootWindow(args[1]);
        AutomationElement row = FindOne(win, args[2]);
        SelectionItemPattern sp;
        if (row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp)) { sp.Select(); Console.WriteLine("row selected"); return 0; }
        throw new Exception("no selection pattern on row");
    }
}
