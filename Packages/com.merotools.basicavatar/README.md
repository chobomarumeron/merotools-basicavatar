# MeroTools BasicAvatar & Project Manager

VRChat アバター改変のシーン管理・基本セットアップ・マテリアル調整・揺れもの制御・診断・Play試着チェックを統合した Unity 2022.3 LTS エディタ拡張です。

## 起動方法

Unity 上部メニュー **`MeroTools ＞ Project Manager`** から起動します（`Alt + 1〜4` でタブ切替）。

※従来の単独ウィンドウ `Tools ＞ MeroTools ＞ BasicAvatar Setup` も互換のため利用できます。

## 主な機能

- **Scene**：アバター専用シーン切り出し、顔写真付き一覧・自動保存切替、FaceEmo 独立編集、引き継ぎパック書き出し／読み込み、軽量モード、アセット整理（一時退避／復元・完全削除）
- **アバター編集**：基本セットアップ一括導入／削除、Texture Budget オブジェクト D&D ピッカー（保護・指定解像度固定）、MA Blendshape Sync 自動追加、マテリアル調整（明るさ統一・アウトライン統一・レンダーキューチェック・除外記憶・複製マテリアル削除）、PhysBone 選択制御＆未使用整理
- **診断**：Console エラーコピー／保存、アップロード前＆ビルド後計測、事故防止チェック、カテゴリ別／履歴別の元に戻す
- **チェックツール**：Play 試着（円形 EX メニュー・ハンドジェスチャー・各種モーション・360°回転＆正面リセット＆速度調整）、Play 高速化オプション＆起動内訳タイマー、VRC 性能・容量実測、ワールド照明＆Bloom 確認

## 必須・連携ツール

- **必須（VCC自動導入）**：VRChat Avatars SDK (`>= 3.10.6`), NDMF (`>= 1.15.1`), LAC (`0.9.0`)
- **任意連携（未導入でもエラーなく動作）**：Modular Avatar, AAO: Avatar Optimizer, VRCFury, Gesture Manager, lilToon, FaceEmo, Unity Post Processing

## ライセンス

MIT License — Copyright (c) 2026 めろんちょぼまる
