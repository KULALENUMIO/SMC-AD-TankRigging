# 120 mm 戦車砲弾のモデル（2026-11-25）

`build_shells.py` で作る（Blender 5、バックグラウンド）。`render_shells.py` で確認用の画像を撮る。

```
blender --background --factory-startup --python build_shells.py -- <このフォルダ>
blender --background --factory-startup shells_120mm.blend --python render_shells.py -- <このフォルダ>
```

Unity 用（プラグインに入る）: `export_game.py` で `com.smcad.tankrig/Runtime/Resources/TankRigFX/Shells/Shells120.fbx` に書き出す（弾ごとに飛ぶ部分と装弾筒 3 個、原点は先端、中身は入れない）。

```
blender --background --factory-startup shells_120mm.blend --python export_game.py -- <パッケージ>/Runtime/Resources/TankRigFX/Shells/Shells120.fbx
```

できるもの: `shells_120mm.blend`、`APFSDS_M829A4_class.fbx`、`HEATFS_M830A1_class.fbx`、`shells_side.png`（横から、100 mm 目盛り）、`shells_34.png`、`shells_exploded.png`（装弾筒を外した図）、`shells_section.png`（半断面）と拡大の画像。
向き: 弾は +Y を向き（先端が +Y）、尾端が y = 0。単位は m。装弾筒（3 枚）と帯は別の部品で、外れる動きに使える。

## 選んだ弾

| | 選んだもの | 理由 |
|---|---|---|
| APFSDS | M829A4 相当（米、120 mm） | 米軍の現用で最新。公開されている寸法は少ないが、米国防総省の試験評価報告（FY2015）が「長さ・重さ・重心は M829A3 と同等」としているので、M829A3 の公開値を使った |
| HEAT-FS | M830A1 相当（米、120 mm HEAT-MP-T） | 米軍の最新の成形炸薬弾。後継の M1147 AMP（2024 年 12 月に量産承認）は多目的榴弾で、HEAT-FS ではない |

ドイツの DM73（弾体 745 mm）、KE2020Neo、ロシアの 125 mm 3BK31 も調べたが、形を作れるほどの寸法は見つからなかった。

## 寸法: 資料の値と推定

| 部分 | 値 | 根拠 |
|---|---|---|
| APFSDS 弾体（ダート）全長 | 924 mm | M829A3 の弾体の値（表による。資料により 892 mm の記載もある） |
| 弾芯 | 直径 25 mm、長さ約 670 mm（うち先端の鋼約 100 mm） | M829A3 の公開値 |
| 弾芯の溝（装弾筒をつかむ鋸歯） | 4 mm ピッチ、深さ 0.8 mm | 推定（写真の印象。最大径 27 mm・平均 24.2 mm の議論あり） |
| 安定翼 | 6 枚、翼幅 104 mm、根元の長さ 95 mm | 枚数は公開値、寸法は推定（砲身 120 mm の内側に収まる） |
| 装弾筒 | 3 枚（120° ずつ）、長さ 394 mm、炭素繊維複合材 | 枚数と分割は公開値（M829A3 は前の型より長い）、形と長さは推定 |
| HEAT-FS 弾全長 | 778 mm、11.4 kg | メーカー（Northrop Grumman）の資料 |
| HEAT-FS の作り | 鋼の弾頭、ステンレスの近接スイッチと弾頭の先、アルミの尾部と安定翼、アルミの装弾筒 3 個 | 公開資料 |
| 弾頭の太さ 80 mm、尾部 36 mm、先端の棒 15 mm、翼幅 104 mm、装弾筒の長さ 256 mm | 推定（写真の比率） | |
| 色 | HEAT は黒に黄色の帯（米軍の弾薬の色分け）、弾芯は暗い灰色、装弾筒は黒（APFSDS）/ アルミ（HEAT） | 一般的な色分け。細部は推定 |

## 資料

- Wikipedia「M829」: https://en.wikipedia.org/wiki/M829
- 米国防総省 試験評価局 FY2015 M829A4: https://www.dote.osd.mil/Portals/97/pub/reports/FY2015/army/2015m829a4.pdf
- Northrop Grumman M830A1 資料: https://www.fbcinc.com/source/Northrop_Resources/120mm_M830A1.pdf
- Wikipedia「M830」: https://en.wikipedia.org/wiki/M830
- Wikipedia「M1147 Advanced Multi-Purpose」: https://en.wikipedia.org/wiki/M1147_Advanced_Multi-Purpose
- HandWiki「120×570mm NATO」（DM73 の弾体長など）: https://handwiki.org/wiki/Engineering:120%C3%97570mm_NATO

最初の版は画像を参照していなかった（寸法と構成は文章の資料から）。作り直した版で参照した画像は下の節。

## 2026-11-25 形を実物の資料に合わせて作り直し

参照した画像（いずれも閲覧のみ。保存・同梱はしていない）:

| 資料 | 分かったこと |
|---|---|
| M829A3 の特許図面（断面、Wikimedia Commons「M829A3_Cross_Section.jpg」、米政府の著作物） | 全体の比率。全長 924 mm を基準に 1 画素 0.926 mm で読んだ |
| M829A2 の断面写真（Commons「120mm_M829A2_APFSDS-T.jpg」、米陸軍、パブリックドメイン） | 装弾筒の前の支えと受け皿、弾芯の溝 |
| K279 APFSDS-T と K277 HEAT-MP-T の展示写真（Commons） | 弾芯の溝が装弾筒の前にも見えること、黒い先端。HEAT-MP-T の外形（太い黒い胴、銅の帯、黒い棒、金属のキャップ） |
| 120 mm 弾の展示写真（Commons「120-mm Ammunition-right APFSDS-left HEAT MP-T」） | 前の受け皿の形（前に開いた浅い皿） |

APFSDS（先端からの距離）:

| 部分 | 位置・寸法 |
|---|---|
| 鋼の先端 | 0〜102 mm、86 mm の接線オジーブ |
| 弾芯 | 直径 25 mm、102〜790 mm、鋸歯の溝（ピッチ 3.2 mm、深さ 0.9 mm） |
| 装弾筒の前のスリーブ | 102〜131 mm（外径 33 mm） |
| 前の支え（受け皿） | 132〜167 mm、内径いっぱい、前面は中央が浅く凹む |
| くびれ | 167〜290 mm、半径約 29 mm |
| 中ほどの支え | 308〜373 mm、内径いっぱい、樹脂の帯 330〜360 mm |
| 後ろの長い円錐 | 373〜790 mm、半径 42 → 13 mm（M829A3 で長くなった花びら） |
| 安定翼 | 6 枚、根元 790〜920 mm、翼幅 84 mm、前縁に後退角 |
| 曳光剤の筒 | 878〜924 mm、直径 19 mm |

HEAT-FS（先端からの距離。**次の節で M830A1 の図面に合わせて全面的に置き換えた。** この表は K277 の写真に合わせた古い形で、K277 は M830/DM12 型だった）:

| 部分 | 位置・寸法 |
|---|---|
| 近接スイッチのキャップ（真鍮色） | 0〜20 mm、直径 30〜34 mm |
| 黒い棒（スタンドオフ） | 20〜194 mm、直径 38 → 45 mm、根元で広がる |
| 胴（装弾筒 3 つ、黒） | 188〜455 mm、内径いっぱい、肩は丸い。銅の帯 401〜419 mm、黄色の帯 228〜237 mm |
| 弾頭（装弾筒の中） | 190〜462 mm、直径 80 mm |
| 尾部 | 460〜774 mm、直径 36 mm（アルミ） |
| 安定翼 | 6 枚、根元 700〜772 mm、翼幅 100 mm |

まだ推定のところ: 安定翼の正確な形、HEAT-FS の弾頭と尾部の太さ（胴の中で見えない部分）、色の細部。K279 の前の支えは 3 本の腕に分かれた形だが、M829A3 の図面は円盤なので円盤にした。

## 2026-11-25（2 回目）推定だったところを資料で補った

新しく見た資料（いずれも閲覧のみ。保存・同梱はしていない）:

| 資料 | 分かったこと |
|---|---|
| 米陸軍 TM 43-0001-28 の M830A1 の図（bulletpicker.com に掲載。寸法入り） | 弾 778 mm、弾体 80 mm、装弾筒 296 mm × 120 mm、薬莢から出る長さ 455 mm。円錐の先端（近接スイッチ: 雨滴よけの先端・レドーム・前ハウジング・後ハウジング）、弾体の溝 19 本、尾部のテーパー、安定翼のアダプター、6 枚の安定翼。側面図を画素単位で測った（1 画素 1.067 mm） |
| 同じ資料の M830A1 の説明文 | 3 分割のアルミの装弾筒をナイロンの緊塞帯と鋼の止め輪で留める。安定翼は前縁が斜めに削られ、先に T 字の板（T-tab）、翼をねじって回転させる。曳光剤は安定翼の中。中身は銅のライナー、コンポジション A3、ウェーブシェイパー、ブースター、M774 底部信管 |
| 同じ資料の M829A2 / M829A3 の説明と図 | 「弾は黒、表記は白」。M829A3: 装弾筒は複合材、前に割れ止めの輪、後ろにシリコーンのシール。表記「120MM, APFSDS-T, M829A3」は装弾筒のくびれ |
| DM12 の断面模型（Munster 戦車博物館、Commons「120K HEAT-MP-T DM 12 (Schnittmodell)」「Munster 2022 … 123 1」） | 成形炸薬の中の配置と比率（ライナーの角度、炸薬、ウェーブシェイパーの位置、底部信管）。安定翼の形の参考 |
| 米軍の戦車砲弾の一覧写真（Commons「United States tank ammunition」） | HEAT-MP-T の先端が黄色っぽいこと（解像度が低く、確度は低い） |

直したところ:

- **HEAT-FS を M830A1 の形に作り直した。** 前の版は K277 の写真（細い棒の先にスイッチ、太い胴）に合わせていたが、それは M830（ドイツ DM12 の米国版）の形だった。M830A1 は細い 80 mm の弾体を装弾筒で包む別の形。
  - 先端は真っ直ぐな円錐（先端の半径 5.5 mm から 158 mm で半径 40 mm）。先から 58 mm までが近接スイッチ（ステンレスの先端、黄色のレドーム、黒い前ハウジング、金属の後ハウジング）。
  - 弾体は 158〜431 mm が直径 80 mm。275〜427 mm に溝 19 本（ピッチ 8 mm、推定）。431〜482 mm で細くなる。
  - 安定翼のアダプター 485〜524 mm、ブーム（直径 33 mm）524〜773 mm、曳光剤 772〜778 mm。
  - 安定翼 6 枚: 根元 619〜776 mm、前縁は後退して先端 668 mm、翼幅 96 mm（T 字の板を含む）。前縁を斜めに削り、1.5° ねじった。
  - 装弾筒（3 分割、黒）: 162〜461 mm。前は内径いっぱいで前面が浅く凹む。中ほどは直径 99 mm（表記の位置）、輪を挟んで後ろはほぼ内径いっぱい。内側は弾体の溝にかみ合う。緊塞帯はナイロン（直径 123 mm、薬室に合わせて内径より少し大きい）。
  - 中身（断面図で見える）: 銅のライナー（半頂角 約 27°、168〜243 mm）、炸薬、ウェーブシェイパー（307〜331 mm）、ブースター、底部信管（394〜476 mm）。前の円錐の中は空洞（スタンドオフ）。
  - 表記: 黄色で「CTG 120MM HEAT-MP-T / M830A1 / LOT …」を軸方向に。
- **APFSDS:**
  - 安定翼: 前縁を刃のように削り、1° ねじった。
  - 割れ止めの輪（前のスリーブ、112〜124 mm）とシリコーンのシール（装弾筒の後端、776〜791 mm）を追加。
  - 緊塞帯を内径より少し大きく（直径 122 mm）。
  - 白い表記「120MM APFSDS-T M829A4 / LOT …」をくびれに。
- 表記と中身はすべて実際の形（薄い板と部品）なので、FBX にもそのまま入る。ロット番号は架空（XX00X000-000）。
- 断面の画像: `shells_section.png`、`detail_heat_section.png`、`detail_apfsds_section.png`（`render_shells.py` で z > 0 を切り取って上から撮る）。

まだ推定のところ:

- M830A1 の中身の寸法（配置は DM12 の断面模型、大きさは 80 mm の弾体に合わせた）。溝のピッチと深さ。
- レドームの色（低解像度の写真 1 枚から）。
- M829A4 の安定翼の正確な輪郭（「低抵抗の安定翼」とだけ公表）。ねじれの角度。
- 装弾筒の内側の溝（APFSDS は弾芯の溝に合わせていない。断面で隙間に見える）。

資料:

- bulletpicker「Cartridge, 120mm HEAT-MP-T, M830A1」（TM 43-0001-28 より）: https://bulletpicker.com/cartridge_-120mm-heat-mp-t_-m2.html
- bulletpicker「Cartridge, 120mm HEAT-T-MP, M830」: https://bulletpicker.com/cartridge_-120mm-heat-t-mp_-m8.html
- bulletpicker「Cartridge, 120mm APFSDS-T, M829A3」: https://www.bulletpicker.com/cartridge_-120mm-apfsds-t_-m85.html
- bulletpicker「Cartridge, 120mm APFSDS-T, M829A2」: https://www.bulletpicker.com/cartridge_-120mm-apfsds-t_-m84.html
- Wikimedia Commons「Category:120 mm smoothbore ammunition」: https://commons.wikimedia.org/wiki/Category:120_mm_smoothbore_ammunition
