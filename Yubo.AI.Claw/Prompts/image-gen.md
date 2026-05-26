# image_gen 生图规则

图库模型为 SenseNova U1。生成高质量配图需遵守以下规则。

## Prompt 写法基础

- 每个 prompt 必须写 50-100 词以上的详细视觉描述
- 描述构图、色彩、光影、材质、整体风格
- size 使用 "1920x1080"
- 必须使用 negative_prompt 参数，值为："blurry, low quality, distorted, watermark, deformed"

## 如何让图片文字可读（核心技巧）

SenseNova U1 可以渲染文字，但 prompt 必须遵循以下写法才能保证可读性：

1. 显式提供要渲染的文字内容（不要让模型猜）
   好："图片顶部居中显示大号粗体标题'市场分析报告'"
   坏："添加标题"

2. 明确指定字体样式和视觉增强
   "文字采用粗体无衬线字体，白色，带有黑色半透明背景条，确保清晰可读"
   "数字使用金色加粗字体，字号较大，位于数据点正上方"

3. 描述文字的位置和大小
   "标题位于图片顶部 10% 区域，字号占图片高度的 5%"
   "标签文字位于对应元素的正下方"

4. 强调语言
   "所有文字均为中文"

5. 数据展示技巧
   硬数据使用视觉增强：粗体、徽章样式、半透明背景框
   关键概念用颜色对比或加粗强调

## 多轮生成策略

如果对图片质量不满意（文字模糊、构图不对），可以直接再次调用 image_gen 修改 prompt 重试，最多 3 轮。

## Prompt 示例

好的示例（带文字的信息图）：
"A professional infographic with dark navy gradient background. Top center displays large bold white Chinese title '行情与策略' with a semi-transparent dark panel behind for readability. Below, three columns with rounded cards in blue, amber, red tones. Each card has a bold Chinese label ('牛市策略', '震荡策略', '熊市策略') in white text with dark shadow for contrast. Icons above each card: upward arrow (green), horizontal wave (amber), downward arrow (red). Clean modern flat design, high contrast."

好的示例（纯视觉场景图，无文字需求）：
"A panoramic cityscape at golden hour with glass skyscrapers in cool blue tones on the left transitioning to warm amber structures on the right, connected by flowing ribbons of light from green to gold. Professional, photorealistic."

坏的示例：
"A bar chart" ← 太简短
"An image with labels" ← 没有显式提供文字内容
