using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using z80emu;

namespace z80view
{
    public interface IAskUserFile
    {
        Task<string> AskFile();
        Task<string> SaveTraceFile();
    }

    public class AskUserFile : IAskUserFile
    {
        private readonly Window owner;

        public AskUserFile(Window owner)
        {
            this.owner = owner;
        }

        public async Task<string> AskFile()
        {
            var filter = new FileDialogFilter() 
            {
                Name = "spectrum program files",
                Extensions = new List<string> { "z80", "tap" }
            };

            var openDialog = new OpenFileDialog();
            openDialog.Title = "Select *.z80 or *.tap file";
            openDialog.AllowMultiple = false;
            openDialog.Filters.Add(filter);

            var files = await openDialog.ShowAsync(this.owner);
            if (files != null && files.Length != 0) 
            {
                return files[0];
            }

            return null;
        }

        public async Task<string> SaveTraceFile()
        {
            var saveDialog = new SaveFileDialog
            {
                Title = "Save execution trace",
                DefaultExtension = "json",
                InitialFileName = "session.trace.json"
            };
            saveDialog.Filters.Add(new FileDialogFilter
            {
                Name = "Z80 execution trace",
                Extensions = new List<string> { "json" }
            });

            return await saveDialog.ShowAsync(this.owner);
        }
    }
}
