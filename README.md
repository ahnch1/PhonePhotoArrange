# PhotoSorter (사진 정리)

## 빌드
- **Visual Studio 2026** + ".NET 데스크톱 개발" 워크로드: `PhotoSorter.sln` 열고 F5 (.NET 10)
- **Visual Studio 2022**: .NET 10 대상 빌드가 지원되지 않습니다. `Directory.Build.props` 의
  `net10.0` 을 `net9.0` 으로 바꾸세요. (.NET 9 는 2026-11 에 지원이 끝났으므로 VS2026 권장)
- 처음 빌드할 때 NuGet 패키지 MetadataExtractor 2.10.0 을 인터넷에서 받습니다.

## 정리 규칙
| 파일 | 이동 위치 |
|---|---|
| 아이폰으로 찍은 HEIC / MOV | `저장폴더\카메라\yyyy-MM-dd\지역\` |
| JPG / JPEG / PNG (아이폰으로 찍은 JPG 포함) | `저장폴더\기타\yyyy-MM-dd\` |
| 촬영 기기 정보가 Apple 이 아닌 HEIC / MOV (화면 녹화 등) | `저장폴더\기타\yyyy-MM-dd\` |
| 그 외 확장자 (MP4, AAE 등) | 건드리지 않음 |

- 라이브 포토(같은 이름의 HEIC + MOV)는 함께 이동합니다.
- 날짜: EXIF 촬영일 → MOV 촬영일 → MOV 헤더 → 파일 수정일 순. 캡쳐는 대부분 파일 수정일이므로 미리보기에서 확인하세요.
- 같은 이름의 파일: 내용이 같으면 건너뛰고(원본 유지), 다르면 `_1` 을 붙입니다.

## 사용 순서
1. 아이폰 사진을 먼저 PC 폴더로 복사합니다. (USB 연결된 아이폰은 일반 폴더가 아니라 직접 지정할 수 없습니다)
2. 원본 폴더, 저장 폴더 선택 → **미리보기** → 확인 → **정리 실행**
3. 잘못 옮겼으면 **마지막 이동 되돌리기** (기록: `저장폴더\_logs`)

처음에는 "복사 (원본 유지)" 로 사본을 만들어 시험해 보세요.

## 지역 이름
OpenStreetMap Nominatim 서비스로 조회합니다. GPS 좌표가 외부로 전송되며, 끄면 `좌표_37.45_126.73` 형식 폴더를 씁니다.
이용 정책상 초당 1건 이하이고 결과는 `%LOCALAPPDATA%\PhotoSorter\geocache.json` 에 저장됩니다.
`위치확인실패` 가 있으면 인터넷 확인 후 미리보기를 다시 누르세요.

## 구조
- `src/PhotoSorter.Core` : MetadataReader(촬영정보), Geocoder(지역), SortPlanner(분류), SortExecutor(이동/되돌리기)
- `src/PhotoSorter.App` : WinForms 화면
