using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UILayout;

namespace ChartConverter
{
    /// <summary>
    /// A list of files or folders, each with a button that takes it out, and a button to add one.
    /// </summary>
    class PathList : VerticalStack
    {
        readonly List<string> paths;
        readonly bool isFolder;
        readonly string typeName;
        readonly string extension;
        readonly Action changedAction;

        readonly VerticalStack rowStack;

        /// <param name="paths">The list itself, which this changes.</param>
        /// <param name="typeName">What the file dialog calls this type of file, or null for folders.</param>
        /// <param name="extension">The type's file extension, without the dot.</param>
        /// <param name="changedAction">Called when a path was added or taken out: the rows need laying out again.</param>
        public PathList(string heading, List<string> paths, string typeName, string extension, Action changedAction)
        {
            this.paths = paths;
            this.typeName = typeName;
            this.extension = extension;
            this.changedAction = changedAction;

            isFolder = (typeName == null);

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            ChildSpacing = 8;

            Children.Add(new TextBlock(heading) { TextColor = Layout.Current.Theme.MutedText });

            Children.Add(rowStack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 4
            });

            Children.Add(new TextButton(isFolder ? "Add Folder" : "Add File") { ClickAction = Add });

            UpdateRows();
        }

        void Add()
        {
            // Beside the last one added
            string startFolder = Path.GetDirectoryName(paths.LastOrDefault());

            if (!Directory.Exists(startFolder))
                startFolder = null;

            string path = isFolder ? Layout.Current.GetFolder(startFolder) : Layout.Current.GetFile(startFolder, typeName, extension);

            if (string.IsNullOrEmpty(path) || paths.Contains(path))
                return;

            paths.Add(path);

            UpdateRows();

            changedAction();
        }

        void Remove(string path)
        {
            paths.Remove(path);

            UpdateRows();

            changedAction();
        }

        void UpdateRows()
        {
            rowStack.Children.Clear();

            if (paths.Count == 0)
                rowStack.Children.Add(new TextBlock("(none)"));

            foreach (string path in paths)
            {
                HorizontalStack row = new HorizontalStack()
                {
                    HorizontalAlignment = EHorizontalAlignment.Stretch,
                    ChildSpacing = 10
                };
                rowStack.Children.Add(row);

                row.Children.Add(new ImageButton(Icons.Small(Icons.Close))
                {
                    ToolTip = "Remove from the List",
                    ClickAction = delegate { Remove(path); }
                });

                row.Children.Add(new FittedTextBlock()
                {
                    Text = path,
                    CutPosition = ETextCutPosition.Start,
                    RequestTextWidth = false,
                    HorizontalAlignment = EHorizontalAlignment.Stretch,
                    VerticalAlignment = EVerticalAlignment.Center
                });
            }
        }
    }
}
