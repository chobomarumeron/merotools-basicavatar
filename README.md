# MeroTools BasicAvatar & Project Manager

VRChat アバター改変の「シーン管理・基本セットアップ・マテリアル調整・揺れもの制御・診断・Play試着チェック」を 1 つのウィンドウにまとめた Unity 2022.3 LTS 用エディタ拡張です。

> **VCC（VRChat Creator Companion / ALCOM）対応**  
> リポジトリページ：https://chobomarumeron.github.io/merotools-basicavatar/

---

## 導入方法（VCC）

1. [VCC リポジトリページ](https://chobomarumeron.github.io/merotools-basicavatar/) を開き、**「Add to VCC」** をクリックしてリポジトリを追加します（初回のみ）。
2. VCC で対象プロジェクトの **Manage Project** を開きます。
3. **`MeroTools BasicAvatar & Project Manager`** を追加（`+`）します。
   - 必須の VRChat Avatars SDK / NDMF / LAC（Avatar Compressor）は自動で解決されます。
   - ※LAC（Avatar Compressor）のリポジトリが VCC に未登録の場合は追加してください。
4. Unity を開き、上部メニュー **`MeroTools ＞ Project Manager`** から起動します（`Alt + 1〜4` でタブ切替）。

---

## できること（4つのタブ）

### 1. Scene（シーン管理・引き継ぎ・整理・軽量化）
- **専用シーン切り出し**：複数アバターが入ったシーンから、選んだアバター 1 体だけの軽量な専用シーンを作成（元シーンは変更しません）。
- **顔写真付きシーン一覧＆自動保存切替**：未保存の変更を自動保存しながらワンクリックでシーン切替。ライト／GestureManager の追加・削除、複製アバターの FaceEmo 独立編集にも対応。
- **引き継ぎパック書き出し／読み込み**：スクリプト・ツール類を自動除外し、フォルダ別容量チェックリスト＆衝突防止の新シーン書き出しで `.unitypackage` を作成。別プロジェクトの Project Manager から顔写真・タグ・除外設定ごとそのまま引き継げます。
- **整理・軽量化**：一時的な軽量モード、シェーダー事前準備、アセット整理（大容量・重複・未使用候補の調査、安全な一時退避／復元、完全削除）、バックアップと復旧。

### 2. アバター編集（セットアップ・マテリアル・揺れもの）
- **セットアップ（一括導入／削除）**：
  - `Anchor Object` 作成（Hips 基準）
  - `MA MeshSettings`（ルート＋配下同期）
  - `AAO Trace And Optimize`
  - `VRCFury Fix Write Defaults (Auto)`
  - `テクスチャ圧縮（Texture Budget / LAC）`：目標容量 (MB) 指定、オブジェクト D&D ピッカーでテクスチャごとに「自動 / 圧縮しない(保護) / 2048 / 1024 / 512 / 256」を設定可能
  - `MA Floor Adjuster`（床・視点調整）
  - `MA Blendshape Sync` 自動スキャン＆一括追加
- **マテリアル（元アセット非破壊・専用フォルダへ複製して調整）**：
  - **明るさ統一**（基準パーツのライティングを髪・衣装へ統一）
  - **アウトライン統一**（メイン画像をなじませた自然な輪郭線設定）
  - **レンダーキューチェック**（前髪透過を壊さない描画順の自動分析）
  - **除外オブジェクト記憶**（配下パーツもまとめて除外・アバターごとに自動保存）
  - **複製マテリアル削除**（使われなくなった複製 `.mat` だけを一括掃除）
- **揺れもの（PhysBone）**：
  - Scene / Hierarchy で選んだパーツに紐づく PhysBone を削除せず ON/OFF
  - 着替えアニメーションで使われる衣装を自動保護しつつ、未使用の非表示 PhysBone を安全に整理

### 3. 診断（エラー出力・計測・事故防止・元に戻す）
- **Console エラー出力**：コンパイルエラーや実行時エラーをワンクリックでクリップボードコピー／テキストファイル保存。
- **アップロード前計測**：かんたん計測（高速）＆ビルド後計測（AAO・圧縮反映）で PC ランク・ポリゴン数・揺れもの・テクスチャ容量を確認。
- **事故防止チェック**：未使用 PB・描画順ズレ・未同期シェイプキーを検出してワンクリック修正。
- **元に戻す**：マテリアルのみ／揺れもののみ／履歴ごとの個別復元に対応。

### 4. チェックツール（Play試着・照明・Bloom）
- **Playモード試着（GestureManager連携）**：
  - VRChat と同じ円形 EX メニュー、左右ハンドジェスチャー
  - 連続歩行・走り・しゃがみ・しゃがみ歩き・伏せ・座り・ジャンプ着地・独自スクワット・体ひねり体操・AFK・Tポーズ＋動きスピード調整
  - 360°回転（正面に戻すボタン・回転速度スライダー付き）
- **Play高速化オプション＆起動内訳タイマー**：
  - `Play中のテクスチャ圧縮をスキップ`（アップロード時は通常通り圧縮）
  - `高速Play（Domain Reloadスキップ）`（Scene Reload は維持）
  - Play 起動時間の内訳表示＆**VRC性能・容量（VRAM・ダウンロード目安・ランク）の実測表示**
- **ワールド照明プレビュー＆Bloom確認**：暗いワールド・ネオン・逆光・前髪の落ち影・Bloom の白飛びを事前確認。

---

## 対応・連携ツール

### 必須（VCCで自動導入）
- VRChat Avatars SDK (`>= 3.10.6`)
- NDMF (`>= 1.15.1`)
- LAC: Avatar Compressor (`0.9.0`)

### 任意（導入済みのものだけ自動で連携・未導入でも動作）
- Modular Avatar / AAO: Avatar Optimizer / VRCFury / Gesture Manager / lilToon / FaceEmo / Unity Post Processing

---

## ライセンス

MIT License — Copyright (c) 2026 めろんちょぼまる
