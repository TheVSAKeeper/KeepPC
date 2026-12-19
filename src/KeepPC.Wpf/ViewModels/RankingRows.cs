using System.Collections.ObjectModel;

namespace KeepPC.Wpf.ViewModels;

internal sealed class RankingRows<T> : ObservableCollection<T>
{
    internal void Update(IEnumerable<T> rows)
    {
        int position = 0;
        foreach (var row in rows)
        {
            if (position == Count) Add(row);
            else if (!EqualityComparer<T>.Default.Equals(this[position], row)) this[position] = row;
            position++;
        }
        while (Count > position) RemoveAt(Count - 1);
    }
}
