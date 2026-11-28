using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ProcessAnalyzer.Models;

/// <summary>
/// 所有可绑定模型对象的基类，提供 <see cref="INotifyPropertyChanged"/> 的最小实现。
/// 采用手写基类而非第三方 MVVM 框架，以保证零外部依赖、便于课程设计讲解。
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>属性赋值并在值真正变化时触发通知；返回是否发生变化。</summary>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
