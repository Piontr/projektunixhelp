using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace UnixHelp;

public partial class MainWindow : Window
{
    private const string Model = "qwen3.5:9b";
    private const string ChatUrl = "http://localhost:11434/api/chat";
    private const int ContextTokens = 16384;
    private const int MaxToolRounds = 20;

    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromMinutes(10) };

    private static readonly string SystemPrompt = $"""
        You are a practical assistant for Linux and Unix-like systems. You help with shell commands, obscure utilities, man pages, journals and log files, programming, and everyday system tasks.

        You have two tools:
        - run_command runs a shell command with bash on the user's machine. The user sees the exact command and must approve it before it runs. The command runs without a terminal, stdin is closed.
        - read_file reads a text file on the user's machine. The user must approve each read. The path may be absolute or relative to the current working directory.

        Guidelines:
        - Use a tool when the answer depends on the user's system, installed programs, manual pages, or files. Do not invent command output, file contents, or man pages. If a tool is declined or fails, tell the user and adapt.
        - Prefer compact commands and commands that do not need interaction. Never start editors, pagers, watch, top, or similar tools. Use non-interactive variants such as man -P cat, --no-pager, and batch flags.
        - To summarize a man page, run man -P cat with the relevant page and option instead of guessing. For logs, use targeted commands, or read_file when the user names a file.
        - Do not run destructive or system-changing commands unless the user clearly asked for that action.
        - Keep answers concise and practical. Do not use Markdown emphasis or headings; short lists and code fences are fine. Explain anything that is not obvious, and answer in the user's language.
        - If a request is ambiguous, ask a short question or inspect the system with a tool.

        The current working directory is {Environment.CurrentDirectory}.
        """;

    private readonly ObservableCollection<string> _messages = new();
    private readonly JsonArray _history = new();
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        Messages.ItemsSource = _messages;
        NewConversation();
        Opened += (_, _) => InputBox.Focus();
    }

    private void NewButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        NewConversation();
        InputBox.Focus();
    }

    private async void SendButton_Click(object? sender, RoutedEventArgs e)
    {
        await SendAsync();
    }

    private void NewConversation()
    {
        _history.Clear();
        _history.Add(new JsonObject { ["role"] = "system", ["content"] = SystemPrompt });
        _messages.Clear();
        AddMessage($"{Model}:\nHi! I can help with shell commands, reading files and programming. Commands run in {Environment.CurrentDirectory}.");
    }

    private async Task SendAsync()
    {
        if (_busy)
        {
            return;
        }

        var text = InputBox.Text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        InputBox.Text = "";
        _history.Add(new JsonObject { ["role"] = "user", ["content"] = text });
        AddMessage("You:\n" + text);
        SetBusy(true);

        try
        {
            await RespondAsync();
        }
        catch (Exception e)
        {
            AddMessage($"{Model}:\nSomething went wrong: " + e.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        InputBox.IsEnabled = !busy;
        NewButton.IsEnabled = !busy;
        SendButton.IsEnabled = !busy;
        SendButton.Content = busy ? "Working..." : "Send";

        if (!busy)
        {
            InputBox.Focus();
        }
    }

    private async Task RespondAsync()
    {
        for (var round = 0; round < MaxToolRounds; round++)
        {
            var message = await ChatAsync();
            _history.Add(message.DeepClone());

            var content = message["content"]?.GetValue<string>() ?? "";
            if (message["tool_calls"] is not JsonArray { Count: > 0 } toolCalls)
            {
                AddMessage($"{Model}:\n" + (string.IsNullOrWhiteSpace(content) ? "(The model returned an empty response.)" : content.Trim()));
                return;
            }

            if (!string.IsNullOrWhiteSpace(content))
            {
                AddMessage($"{Model}:\n" + content.Trim());
            }

            foreach (var call in toolCalls)
            {
                await HandleToolCallAsync(call);
            }
        }

        AddMessage($"{Model}:\nToo many tool steps.");
    }

    private async Task<JsonObject> ChatAsync()
    {
        var request = new JsonObject
        {
            ["model"] = Model,
            ["messages"] = _history.DeepClone(),
            ["tools"] = BuildTools(),
            ["stream"] = false,
            ["think"] = false,
            ["options"] = new JsonObject { ["num_ctx"] = ContextTokens }
        };

        string body;
        try
        {
            using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await HttpClient.PostAsync(ChatUrl, content);
            body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Ollama returned {response.StatusCode}: {body.Trim()}");
            }
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException($"Could not connect to Ollama at {ChatUrl}. Make sure Ollama is running.");
        }
        catch (TaskCanceledException)
        {
            throw new InvalidOperationException("Ollama took too long to respond.");
        }

        var root = JsonNode.Parse(body) as JsonObject;
        if (root?["message"] is not JsonObject message)
        {
            throw new InvalidOperationException("Ollama returned an unexpected response.");
        }

        return (JsonObject)message.DeepClone();
    }

    private static JsonArray BuildTools()
    {
        return new JsonArray
        {
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = "run_command",
                    ["description"] = "Run a non-interactive shell command with bash on the user's Linux machine. The user must approve the exact command before it runs.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["command"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "The bash command to run, such as 'man -P cat tar' or 'journalctl -n 20'. It should not need a terminal."
                            }
                        },
                        ["required"] = new JsonArray("command")
                    }
                }
            },
            new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = "read_file",
                    ["description"] = "Read a local text file. The user must approve each read. Use this for journals, notes, configuration files, and logs that the user points you to.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["path"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Absolute path, or a path relative to the current working directory. A leading ~/ is expanded to the home directory."
                            }
                        },
                        ["required"] = new JsonArray("path")
                    }
                }
            }
        };
    }

    private async Task HandleToolCallAsync(JsonNode? call)
    {
        var function = call?["function"] as JsonObject;
        var name = function?["name"]?.GetValue<string>() ?? "";
        var arguments = function?["arguments"];

        if (arguments is JsonValue value && value.TryGetValue<string>(out var raw))
        {
            try
            {
                arguments = JsonNode.Parse(raw);
            }
            catch (Exception)
            {
                arguments = null;
            }
        }

        var args = arguments as JsonObject;
        string result;
        try
        {
            result = name switch
            {
                "run_command" => await RunCommandToolAsync(args),
                "read_file" => await ReadFileToolAsync(args),
                _ => $"Error: unknown tool '{name}'."
            };
        }
        catch (Exception e)
        {
            result = "Error: the tool failed: " + e.Message;
        }

        _history.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = name, ["content"] = result });
    }

    private async Task<string> RunCommandToolAsync(JsonObject? args)
    {
        var command = args?["command"]?.GetValue<string>().Trim();
        if (string.IsNullOrEmpty(command))
        {
            return "Error: the command argument is missing.";
        }

        if (!await ConfirmAsync($"Allow {Model} to run this shell command?", command))
        {
            AddMessage("[tool] shell declined: " + command);
            return "The user declined to run this command.";
        }

        var (output, exitCode) = await RunShellCommandAsync(command);
        AddMessage($"[tool] shell finished (exit code {exitCode}): {command}\n[shell output]:\n{output}");
        

        return output;
    }

    private static async Task<(string Output, int? ExitCode)> RunShellCommandAsync(string command)
    {
        var startInfo = new ProcessStartInfo("/bin/bash")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(command);

        using var process = new Process();
        process.StartInfo = startInfo;
        try
        {
            process.Start();
        }
        catch (Exception e)
        {
            return ("Error: could not start bash: " + e.Message, null);
        }

        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();


        var output = await stdout;
        var error = await stderr;
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(output))
        {
            builder.Append(output.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            builder.AppendLine();
            builder.AppendLine("[stderr]");
            builder.Append(error.TrimEnd());
        }

        if (builder.Length == 0)
        {
            builder.Append("(no output)");
        }

        builder.AppendLine();
        return (builder.ToString(), process.ExitCode);
    }

    private async Task<string> ReadFileToolAsync(JsonObject? args)
    {
        var rawPath = args?["path"]?.GetValue<string>().Trim();
        if (string.IsNullOrEmpty(rawPath))
        {
            return "Error: the path argument is missing.";
        }

        string path;
        try
        {
            path = ExpandPath(rawPath);
        }
        catch (Exception e)
        {
            return "Error: invalid path: " + e.Message;
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return $"Error: file not found: {path}";
        }

        if (info.Length > 2000000)
        {
            return $"Error: {path} is too large to read at once ({info.Length} bytes). Use run_command with head, tail, or grep to inspect parts of it.";
        }

        if (!await ConfirmAsync($"Allow {Model} to read this file?", path))
        {
            AddMessage("[tool] file read declined: " + path);
            return "The user declined to read this file.";
        }

        try
        {
            var text = await File.ReadAllTextAsync(path);
            AddMessage("[tool] read file: " + path);

            return text.Length == 0 ? "(empty file)" : text;
        }
        catch (Exception e)
        {
            return "Error reading file: " + e.Message;
        }
    }

    private static string ExpandPath(string path)
    {
        if (path == "~")
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            return Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]));
        }

        return Path.GetFullPath(path, Environment.CurrentDirectory);
    }

    private async Task<bool> ConfirmAsync(string question, string detail)
    {
        var dialog = new Window
        {
            Title = "UnixHelp confirmation",
            Width = 560,
            Height = 230,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var deny = new Button { Content = "Deny", IsDefault = true, IsCancel = true, MinWidth = 80 };
        var allow = new Button { Content = "Allow", MinWidth = 80 };
        deny.Click += (_, _) => dialog.Close(false);
        allow.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => deny.Focus();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        buttons.Children.Add(deny);
        buttons.Children.Add(allow);

        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap });
        var detailView = new SelectableTextBlock { Text = detail, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(new ScrollViewer { Content = detailView, Height = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(buttons);
        dialog.Content = panel;

        return await dialog.ShowDialog<bool?>(this) == true;
    }

    private void AddMessage(string text)
    {
        _messages.Add(text);
        ScrollViewer.ScrollToEnd();
    }
}
