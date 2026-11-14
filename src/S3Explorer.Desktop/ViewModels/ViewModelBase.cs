using Amazon.S3;
using CommunityToolkit.Mvvm.ComponentModel;
using S3Explorer.Core.Capabilities;

namespace S3Explorer.Desktop.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _errorMessage;

    /// <summary>Runs an action, showing failures as <see cref="ErrorMessage"/> instead of crashing the UI.</summary>
    protected async Task<bool> RunAsync(Func<Task> action)
    {
        ErrorMessage = null;
        IsBusy = true;
        try
        {
            await action();
            return true;
        }
        catch (Exception e)
        {
            ErrorMessage = Describe(e);
            OnFailed(e);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected virtual void OnFailed(Exception e) { }

    public static string Describe(Exception e) => e switch
    {
        FeatureNotSupportedException f => f.Message,
        AmazonS3Exception { ErrorCode: "AccessDenied" } s3 => $"Access denied — these credentials aren't allowed to do that. ({s3.Message})",
        AmazonS3Exception s3 => $"{s3.ErrorCode ?? ((int)s3.StatusCode).ToString()}: {s3.Message}",
        HttpRequestException http => $"Couldn't reach the server: {http.Message}",
        _ => e.Message,
    };
}

/// <summary>A view model shown in its own window. Call <see cref="Close"/> to dismiss it.</summary>
public abstract partial class DialogViewModel : ViewModelBase
{
    public abstract string Title { get; }

    public bool Result { get; private set; }

    public event Action<bool>? CloseRequested;

    protected void Close(bool result)
    {
        Result = result;
        CloseRequested?.Invoke(result);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Cancel() => Close(false);
}
