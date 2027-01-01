# かんたんCD

Windows 11 で音楽CDを一枚ずつ、曲名付きのMP3に取り込むためのアプリです。ラベンダー色の画面にジャケットと曲順を並べました。

**開発中のプレビュー版です。** [紹介サイトと操作デモ](https://harukana.asomana.workers.dev/apps/kantan-cd/)

## 使い方

1. [配布ページ](https://github.com/nf2mzyg2tb-eng/kantan-cd/releases)から Windows x64 用 ZIP をダウンロードして展開します。
2. CDのアイコンの `かんたんCD.exe`（拡張子が非表示の場合は `かんたんCD`）を開き、音楽CDを入れます。
3. アルバムと曲名が合っていれば「取り込む」を押します。
4. 全曲の保存が終わると完了音が鳴り、CDが自動排出され、保存フォルダが開きます。次のCDを入れると再び曲名を探します。

Windows 11 x64、音楽CD対応ドライブ、Windows Media Foundation が必要です。CD情報の検索にはインターネットを使います。Codexや開発用ソフトは不要です。アプリにコード署名はありません。配布元とハッシュ値を確認してください。

CDなしで画面を確かめる場合は展開先のPowerShellで `.\かんたんCD.exe --demo` を実行します。架空のアルバムを使った画面体験専用で、ドライブと保存先は操作しません。

## 取り込みの仕様

- デスクトップのアルバム名フォルダに全曲をMP3（320 kbps）で保存します。例は `01_青い朝.mp3`。複数枚組の情報がある場合は `2-01_曲名.mp3` のようにディスク番号を付けます。
- ID3v2.3 にタイトル、アーティスト、アルバム、曲順、ディスク番号、取得できたジャケットを記録します。
- CDの識別番号で見つからないときは、曲の長さが近い候補を表示します。曲名が見つからなければアルバム名やアーティスト名で探せます。配信版の候補は曲数と曲順を確認して選んでください。配信版のジャケットは保存しません。
- 曲名が手元にあるときは「自分で曲名を入力する」から「曲名をまとめて貼り付け」を選べます。1行につき1曲、CDと同じ曲数をコピーしてください。先頭に「アルバム名：…」「アーティスト：…」の2行を付けると、両方まとめて入力できます。
- 重複時は確認し、再度取り込む場合は連番のフォルダを使います。既存の曲には上書きしません。
- 読み取りエラーは自動で再試行し、失敗した曲だけを後から試せます。完全に読み取れたかを外部データベースで検証する機能はありません。
- データCD、先頭がデータトラックのCD、特殊なディスクや一部ドライブは対象外です。音源の利用条件をご確認ください。

## 通信と保存データ

[MusicBrainz](https://musicbrainz.org/) にDisc IDと曲の開始位置などの目次情報を送ります。候補の画像は [Cover Art Archive](https://coverartarchive.org/) からリリースIDで取得します。再検索の「探す」を押すと、検索語をMusicBrainzと日本の [iTunes Store](https://developer.apple.com/library/archive/documentation/AudioVideo/Conceptual/iTuneSearchAPI/) に送ります。iTunes Storeの検索結果からは曲名などの文字情報と曲順、曲の長さを利用します。音声、手入力した曲名、貼り付けた曲目表は送信しません。重複確認用にディスクIDや保存フォルダ名を `%LOCALAPPDATA%\KantanCD\history.json` に記録します。

## 開発

.NET 10 SDK でビルドします。

```sh
dotnet run --project Tests -c Release
dotnet publish App/KantanCD.csproj -c Release -o artifacts
```

Windows での動作確認には一時フォルダから `かんたんCD.exe --smoke-test` を実行します。画面描画と合成PCMのMP3変換を確認し、作業フォルダに preview.png を出力します。音声処理には [NAudio](https://github.com/naudio/NAudio) を使用しています。ライセンスは NOTICE.txt にあります。
