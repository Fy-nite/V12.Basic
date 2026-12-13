using System;
using MongoDB.Bson.Serialization.Attributes;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Components.Origami
{
    /// <summary>Which browser the Origami file dialog shows.</summary>
    public enum FileDialogMode
    {
        /// <summary>Pick an existing file.</summary>
        Open = 0,
        /// <summary>Pick a destination file name.</summary>
        Save = 1,
        /// <summary>Pick a directory.</summary>
        SelectFolder = 2,
    }

    /// <summary>
    /// Origami file dialog (<c>Prowl.OrigamiUI.FileDialog</c>) as a V12 component.
    ///
    /// Attach it to an element inside a UI canvas, configure <see cref="Mode"/>,
    /// <see cref="StartPath"/> and the extension filters, then call
    /// <see cref="Open"/>. The Paper renderer opens the dialog and calls
    /// <see cref="InvokeCompleted"/> with the chosen path (or null when the user
    /// cancels). The path is kept in <see cref="Result"/>.
    ///
    /// Set <see cref="Inline"/> to draw the browser inside the element's own
    /// rect instead of as a modal overlay; <see cref="Width"/> and
    /// <see cref="Height"/> size that inline surface. A dialog placed under a
    /// world-space canvas (<c>CanvasComponent.ScreenSpace="false"</c>) is always
    /// drawn inline in that canvas, because the overlay is screen-space and
    /// would otherwise be painted into the world texture as well. Origami's
    /// embedded browser is an open-file browser, so <see cref="Mode"/> only
    /// affects the overlay form.
    ///
    /// This component is pure UI state: it has no Prowl dependency, so the
    /// Godot fallback can still capture and lay it out.
    /// </summary>
    [ComponentEntry("UI", "File Dialog", SortOrder = 67, Icon = "folder")]
    public class FileDialogComponent : ComponentBase
    {
        public override string Name => "FileDialog";
        public override string Description => "Origami file dialog (open, save, select folder)";

        /// <summary>Open, save, or select-folder browser.</summary>
        public FileDialogMode Mode { get; set; } = FileDialogMode.Open;

        /// <summary>Directory the browser starts in. Empty uses the platform desktop.</summary>
        public string StartPath { get; set; } = string.Empty;

        /// <summary>
        /// Extension suffixes such as <c>".txt"</c> / <c>".png"</c>. Origami
        /// matches them with <c>EndsWith</c>, so do not pass globs like "*.txt".
        /// A <see cref="List{T}"/> so WorldML can fill it from an attribute or
        /// a list block.
        /// </summary>
        public List<string> Filters { get; set; } = new();

        /// <summary>Labels matching <see cref="Filters"/>, e.g. "Text files".</summary>
        public List<string> FilterLabels { get; set; } = new();

        /// <summary>Draw the browser inside this element instead of as a modal overlay.</summary>
        public bool Inline { get; set; }

        /// <summary>
        /// Open the dialog when this component attaches to its element. Lets a
        /// WorldML-authored dialog show itself without script code.
        /// </summary>
        public bool AutoOpen { get; set; }

        /// <summary>Inline browser width in pixels (0 = fill a world canvas or use 640).</summary>
        public float Width { get; set; }

        /// <summary>Inline browser height in pixels (0 = fill a world canvas or use 420).</summary>
        public float Height { get; set; }

        /// <summary>
        /// Named UI action invoked on completion. <c>args.Owner</c> is this
        /// element, <c>args.On</c> is true when a path was chosen, and
        /// <c>args.Index</c> is <see cref="Mode"/>. Read the path from
        /// <see cref="Result"/>.
        /// </summary>
        public string Action { get; set; } = string.Empty;

        /// <summary>Chosen path (empty when cancelled).</summary>
        [BsonIgnore]
        public string Result { get; private set; } = string.Empty;

        /// <summary>True from an <see cref="Open"/> request until the dialog completes.</summary>
        [BsonIgnore]
        public bool IsOpen { get; private set; }

        /// <summary>Monotonic request counter the renderer watches. Not serialized.</summary>
        [BsonIgnore]
        public long RequestId { get; private set; }

        /// <summary>True when the latest request asks the renderer to close the dialog.</summary>
        [BsonIgnore]
        public bool RequestCancel { get; private set; }

        /// <summary>Called with the chosen path, or null on cancel.</summary>
        [BsonIgnore]
        public Action<string?>? OnCompleted { get; set; }

        /// <summary>Ask the renderer to show the dialog.</summary>
        public void Open()
        {
            RequestCancel = false;
            RequestId++;
            IsOpen = true;
            Result = string.Empty;
            MarkDirty();
            // The start path is usually assigned immediately before Open().
            // Capture it before the renderer consumes the request, or the
            // dialog opens with the previous (often empty) path.
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            if (AutoOpen) Open();
        }

        /// <summary>Ask the renderer to close the dialog as a cancel.</summary>
        public void Cancel()
        {
            if (!IsOpen) return;
            RequestCancel = true;
            RequestId++;
            MarkDirty();
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        /// <summary>
        /// Completes an open request. Called by the Paper renderer with the
        /// chosen path, or null when the user dismissed the dialog.
        /// </summary>
        public void InvokeCompleted(string? path)
        {
            Result = path ?? string.Empty;
            IsOpen = false;
            RequestCancel = false;
            MarkDirty();

            bool hasPath = !string.IsNullOrEmpty(Result);
            try
            {
                if (OnCompleted != null)
                {
                    OnCompleted(hasPath ? Result : null);
                }
                else
                {
                    UiActions.Invoke(Action, new UiActionArgs(Owner, On: hasPath, Index: (int)Mode));
                }
            }
            catch { }

            GameRoot.Instance?.MarkRenderDirty();
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
