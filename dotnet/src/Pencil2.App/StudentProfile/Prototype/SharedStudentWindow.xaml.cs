using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Pencil2.App.StudentProfile.Prototype;

public partial class SharedStudentWindow : Window
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly Uri RecordUri = new("http://127.0.0.1:19091/student");
    private readonly bool _editor;
    private long? _version;

    internal SharedStudentWindow(bool editor)
    {
        InitializeComponent();
        _editor = editor;
        Office.Text = editor ? "مكتب المختص الاجتماعي" : "مكتب المدير · عرض فقط";
        Title = $"{Title} — {Office.Text}";
        Save.Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void LoadRecord(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            StudentRecord? record = await Client.GetFromJsonAsync<StudentRecord>(RecordUri).ConfigureAwait(true);
            ShowRecord(record);
            Feedback.Text = "تم تحميل آخر حالة محفوظة.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Feedback.Text = "تعذر تحميل السجل. تحقق من اتصال نفق SSH ثم أعد المحاولة.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void SaveRecord(object sender, RoutedEventArgs e)
    {
        if (!_editor || _version is not long version || State.SelectedValue is not string status)
        {
            return;
        }

        SetBusy(true);
        try
        {
            string json = JsonSerializer.Serialize(new StudentRecord(status, version), JsonSerializerOptions.Web);
            using StringContent request = new(json, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await Client.PutAsync(RecordUri, request).ConfigureAwait(true);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                _version = null;
                Feedback.Text = "حُفظ تعديل أحدث في مكتب آخر. اختَر تحديث العرض، ثم راجع الحالة قبل إعادة التعديل.";
                return;
            }

            response.EnsureSuccessStatusCode();
            ShowRecord(await response.Content.ReadFromJsonAsync<StudentRecord>().ConfigureAwait(true));
            Feedback.Text = "تم الحفظ. يستطيع المدير رؤية التعديل عند تحديث العرض.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _version = null;
            Feedback.Text = "تعذر تأكيد الحفظ. حدّث العرض لمعرفة آخر حالة محفوظة.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowRecord(StudentRecord? record)
    {
        if (record is null)
        {
            throw new JsonException("Missing prototype student record.");
        }

        State.SelectedValue = record.Status;
        _version = record.Version;
        RecordVersion.Text = $"نسخة السجل {record.Version}";
    }

    private void SetBusy(bool busy)
    {
        Refresh.IsEnabled = !busy;
        State.IsEnabled = Save.IsEnabled = !busy && _editor && _version.HasValue;
    }

    private sealed record StudentRecord(string Status, long Version);
}
