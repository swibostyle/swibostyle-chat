using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SwiboStyle.Chat.Agents;

/// <summary>一定の間隔で処理を回す hosted サービスの基底。停止の例外ではループを抜け、他の例外は記録して次の周へ進む。</summary>
public abstract class PollingBackgroundService(ILogger logger) : BackgroundService
{
    /// <summary>処理の間隔。</summary>
    protected abstract TimeSpan PollInterval { get; }

    /// <summary>開始時に一度だけ記録する文言。</summary>
    protected abstract string StartLogMessage { get; }

    /// <summary>エラーの記録に出すサービス名。</summary>
    protected virtual string ServiceLabel => GetType().Name;

    /// <summary>一周ぶんの処理。</summary>
    protected abstract Task PollAsync(CancellationToken ct);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(StartLogMessage);
        using var timer = new PeriodicTimer(PollInterval);
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await PollAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{Service} のループでエラーが発生しました。", ServiceLabel);
            }
        }
    }
}
