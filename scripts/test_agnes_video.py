"""
Agnes-Video-V2.0 视频生成测试脚本
文档: https://agnes-ai.com/doc/agnes-video-v20

用法:
    python scripts/test_agnes_video.py --key YOUR_API_KEY [--mode text2video|image2video|keyframes]
    python scripts/test_agnes_video.py --key YOUR_API_KEY --video-id VIDEO_ID  # 查询已有任务
"""

import argparse
import json
import time
import sys
import os

import httpx

BASE_URL = "https://apihub.agnes-ai.com"
MODEL = "agnes-video-v2.0"


def create_video_task(client: httpx.Client, payload: dict) -> dict:
    """创建视频生成任务"""
    url = f"{BASE_URL}/v1/videos"
    try:
        r = client.post(url, json=payload, timeout=30)
        r.raise_for_status()
        return r.json()
    except httpx.HTTPStatusError as e:
        print(f"[ERROR] 创建任务失败 (HTTP {e.response.status_code}): {e.response.text}")
        sys.exit(1)


def poll_video_result(client: httpx.Client, video_id: str, interval: int = 10, max_wait: int = 600) -> dict:
    """轮询视频生成结果 (推荐: 用 video_id 查询)"""
    url = f"{BASE_URL}/agnesapi?video_id={video_id}&model_name={MODEL}"

    elapsed = 0
    while elapsed < max_wait:
        try:
            r = client.get(url, timeout=30)
            r.raise_for_status()
            result = r.json()
        except httpx.HTTPStatusError as e:
            print(f"[ERROR] 查询失败 (HTTP {e.response.status_code}): {e.response.text}")
            sys.exit(1)

        status = result.get("status", "unknown")
        progress = result.get("progress", 0)
        print(f"  [{elapsed:>4d}s] status={status}, progress={progress}%")

        if status == "completed":
            return result
        if status == "failed":
            print(f"[ERROR] 视频生成失败: {result.get('error')}")
            sys.exit(1)

        time.sleep(interval)
        elapsed += interval

    print(f"[ERROR] 超时 ({max_wait}s)，视频仍未生成完成")
    sys.exit(1)


def download_video(client: httpx.Client, url: str, save_path: str) -> None:
    """下载视频到本地"""
    print(f"  下载中: {url[:80]}...")
    with open(save_path, "wb") as f:
        with client.stream("GET", url, timeout=120) as r:
            for chunk in r.iter_bytes():
                f.write(chunk)
    size_mb = os.path.getsize(save_path) / (1024 * 1024)
    print(f"  已保存: {save_path} ({size_mb:.2f} MB)")


def build_payload(mode: str, prompt: str, image: str | None, extra_images: list[str] | None) -> dict:
    """根据模式构建请求 payload"""
    payload = {
        "model": MODEL,
        "prompt": prompt,
        "height": 768,
        "width": 1152,
        "num_frames": 121,   # ~5秒 @ 24fps
        "frame_rate": 24,
    }

    if mode == "image2video" and image:
        payload["image"] = image
    elif mode == "keyframes" and extra_images:
        payload["extra_body"] = {
            "image": extra_images,
            "mode": "keyframes",
        }

    return payload


def main():
    parser = argparse.ArgumentParser(description="Agnes-Video-V2.0 测试脚本")
    parser.add_argument("--key", required=True, help="Agnes AI API Key")
    parser.add_argument("--video-id", default=None, help="直接查询已有的 video_id (跳过创建)")
    parser.add_argument(
        "--mode",
        choices=["text2video", "image2video", "keyframes"],
        default="text2video",
        help="生成模式 (默认: text2video)",
    )
    parser.add_argument("--prompt", default=None, help="自定义 prompt")
    parser.add_argument("--image", default=None, help="图生视频用的图片 URL")
    parser.add_argument(
        "--extra-images", nargs="+", default=None,
        help="关键帧模式用的多张图片 URL",
    )
    parser.add_argument("--poll-interval", type=int, default=10, help="轮询间隔秒数 (默认: 10)")
    parser.add_argument("--max-wait", type=int, default=600, help="最大等待秒数 (默认: 600)")
    parser.add_argument("--output", default=None, help="输出文件名 (默认: output_video_<timestamp>.mp4)")

    args = parser.parse_args()

    client = httpx.Client(
        follow_redirects=True,
        headers={"Authorization": f"Bearer {args.key}"},
    )

    # ========== 查询已有任务模式 ==========
    if args.video_id:
        print(f"=== 查询已有任务 ===")
        print(f"  video_id: {args.video_id}")
        url = f"{BASE_URL}/agnesapi?video_id={args.video_id}&model_name={MODEL}"
        r = client.get(url, timeout=30)
        r.raise_for_status()
        result = r.json()
        print(json.dumps(result, indent=2, ensure_ascii=False))

        if result.get("status") == "completed" and result.get("remixed_from_video_id"):
            out = args.output or f"output_{args.video_id[:20]}.mp4"
            download_video(client, result["remixed_from_video_id"], out)
        return

    # ========== 新建任务模式 ==========
    default_prompts = {
        "text2video": "A golden retriever running along a beach at sunset, splashing through shallow waves, "
                       "cinematic tracking shot, warm golden hour lighting, realistic motion",
        "image2video": "The character slowly turns around and looks at the camera, natural expression, "
                        "cinematic camera movement, soft lighting",
        "keyframes": "Create a smooth cinematic transition between the keyframes, "
                      "maintaining visual consistency and natural camera movement",
    }

    prompt = args.prompt or default_prompts[args.mode]
    output = args.output or f"output_video_{int(time.time())}.mp4"

    print(f"=== Agnes-Video-V2.0 测试 ===")
    print(f"  模式:   {args.mode}")
    print(f"  Prompt: {prompt[:80]}...")
    print()

    payload = build_payload(args.mode, prompt, args.image, args.extra_images)
    print(f"[1/3] 创建视频任务...")
    print(f"  payload: {json.dumps(payload, ensure_ascii=False)[:200]}...")

    task = create_video_task(client, payload)
    task_id = task.get("task_id", "")
    video_id = task.get("video_id", "")
    print(f"  task_id:  {task_id}")
    print(f"  video_id: {video_id}")
    print(f"  status:   {task.get('status')}")
    print()

    print(f"[2/3] 等待视频生成 (间隔 {args.poll_interval}s, 最长 {args.max_wait}s)...")
    result = poll_video_result(client, video_id, args.poll_interval, args.max_wait)
    print()

    video_url = result.get("remixed_from_video_id", "")
    print(f"[3/3] 生成完成!")
    print(f"  时长: {result.get('seconds')}s")
    print(f"  分辨率: {result.get('size')}")
    print(f"  视频URL: {video_url}")

    if video_url:
        download_video(client, video_url, output)
    else:
        print("  [WARN] 未获取到视频URL，可能需要手动查看")

    print()
    print("=== 测试完成 ===")


if __name__ == "__main__":
    main()
