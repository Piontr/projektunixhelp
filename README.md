# UnixHelp

UnixHelp jest prostym asystentem AI wspierającym korzystanie z systemu operacyjnego zbudowany za pomocą c# i interfejsu Avalonia. Komunikuje się z lokalnym modelem działającym na serwerze Ollama (w tym przypadku qwen3.5:9b). Jego celem jest pomaganie w korzystaniu z zawansowanych funkcji systemu poprzez pomaganie z pytaniami programistycznymi, wykonywanie komend w bashu oraz czytanie (potencjalnie skomplikowanych) plików jak np. dokumentacje czy logi.

W celu wykonania swoich zadań, ponad zwykłym chatbotem ma też dostęp do dwóch prostych narzędzi:
- `run_command` wykonujące polecenia w bashu.
- `read_file` bespośrednio czytające zawartość plików.

Dla bezpieczeństwa oba narzędzia wymagają potwierdzenia użytkownika.

## Wymagania

- System Linux wspierający ekosystem .NET, Interfejsy Avalonia i serwer Ollama. (Windows i inne systemy też powinny działać pod warunkiem zmienienia programu wykonującego komendy w kodzie źródłowym z /bin/bash na lokalny odpowiednik; odpowiedzi są dostosowane do systemów Linux, więc na Windows będą niedokładne)
- .NET SDK 11
- Ollama
- Model qwen3.5:9b zainstalowany w ollamie. (Inne podobne modele też działają. Wybór innego modelu wymaga zmiany kodzie źródłowym)

## Uruchomienie

```bash
# Terminal 1 (jeżeli już nie uruchomiono):
ollama serve

# Terminal 2:
dotnet run
```
